using System.Diagnostics;
using System.Reflection;
using Cosmoteer.Crew;
using Cosmoteer.Ships;
using Cosmoteer.Ships.Crew.Jobs;
using Cosmoteer.Ships.Parts;
using Cosmoteer.Ships.Parts.Crew;
using Halfling.Geometry;
using HarmonyLib;

namespace CloudCrew;

public static class Entry
{
    private const string Id = "cloudsuite.cloudcrew";
    private static int started;
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CloudCrew.log");

    internal static void Log(string message)
    {
        try { lock(LogPath){ if(File.Exists(LogPath)&&new FileInfo(LogPath).Length>8388608)File.Move(LogPath,LogPath+".previous",true); File.AppendAllText(LogPath, $"{DateTime.Now:s} {message}\n"); }} 
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void InstallModule()
    {
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        try
        {
            var game = typeof(Job).Assembly;
            if (game.ManifestModule.ModuleVersionId != Guid.Parse("fd7c0bba-64d3-40b4-a571-bf8b34eb4277"))
            {
                Log("Skipped: unsupported game build " + game.ManifestModule.ModuleVersionId);
                return;
            }
            var target = AccessTools.DeclaredMethod(typeof(JobManager), "GetCrewForJob",
                [typeof(Job), typeof(List<CrewSoul>), typeof(HashSet<CrewSoul>), typeof(int), typeof(int)]);
            if (target == null) throw new MissingMethodException("GetCrewForJob");
            new Harmony(Id).Patch(target, prefix: new HarmonyMethod(typeof(Dispatch), nameof(Dispatch.Prefix)));
            Log("CloudCrew 0.2.2 bound dispatch active");
            Freight.Install(new Harmony(Id),target);
        }
        catch (Exception error) { Log("Patch failed: " + error); }
    }
}

internal static class Dispatch
{
    [ThreadStatic] private static Work? buffer;
    private static long calls, stable, filled, waiting, fallback, elapsed, candidates, routes;
    private static int disabled;

    internal static bool Prefix(Job __0, List<CrewSoul> __1, HashSet<CrewSoul> __2,
                                int __3, ref bool __result)
    {
        if (Volatile.Read(ref disabled) != 0 || __3 <= 0 || __1.Count != 0 || __2.Count != 0)
            return true;
        if (__0 is not (PartCrewJob or ResourceTransferJob)) return true;
        var start = Stopwatch.GetTimestamp();
        var work = buffer ??= new Work();
        if (work.Active) return true;
        work.Active = true;
        try
        {
            var outcome = work.Select(__0, __3);
            switch (outcome)
            {
                case Outcome.Original:
                    Interlocked.Increment(ref fallback);
                    return true;
                case Outcome.Filled:
                    foreach (var person in work.Selected)
                    {
                        __1.Add(person);
                        __2.Add(person);
                    }
                    __result = true;
                    Interlocked.Increment(ref filled);
                    break;
                default:
                    __result = false;
                    if (outcome == Outcome.Stable) Interlocked.Increment(ref stable);
                    else Interlocked.Increment(ref waiting);
                    break;
            }
            return false;
        }
        catch (Exception error)
        {
            __1.Clear();
            __2.Clear();
            if (Interlocked.Exchange(ref disabled, 1) == 0) Entry.Log("Disabled: " + error);
            return true;
        }
        finally
        {
            Interlocked.Add(ref candidates, work.Checked);
            Interlocked.Add(ref routes, work.Searches);
            work.Reset();
            Interlocked.Add(ref elapsed, Stopwatch.GetTimestamp() - start);
            long count = Interlocked.Increment(ref calls);
            if (count % 100000 == 0)
                Entry.Log($"calls={count} stable={stable} filled={filled} waiting={waiting} vanilla={fallback} candidates={candidates} paths={routes} prefix_ms={elapsed * 1000.0 / Stopwatch.Frequency:F1}");
        }
    }
}

internal enum Outcome { Original, Stable, Filled, Waiting }

internal sealed class Work
{
    internal bool Active;
    internal int Checked, Searches;
    internal readonly List<CrewSoul> Selected = new();
    private readonly List<Ship> helpers = new();
    private readonly Dictionary<CrewSoul,int> scores = new();
    private readonly List<CrewSoul> reachable = new();

    internal void Reset()
    {
        Selected.Clear();
        helpers.Clear();
        scores.Clear();
        reachable.Clear();
        Checked = Searches = 0;
        Active = false;
    }

    internal Outcome Select(Job job, int desired)
    {
        var ship = job.Ship;
        var sink = job.Part;
        if (ship == null || sink == null || sink.Ship != ship || job.IsNonActive ||
            job.StaticCrewAssignments || job.AssignedCrew.Count > desired) return Outcome.Original;

        Part? source = null;
        if (job is ResourceTransferJob transfer)
        {
            source = transfer.Source?.Part;
            if (transfer.IsManual || transfer.TradeType!=TradeType.None || transfer.Sink.IsConstructionSink || source == null ||
                source.Ship != ship || transfer.Source is CrewSoul) return Outcome.Original;
        }
        bool sinkBound = CrewSource.IsPartTargeted(sink);
        bool sourceBound = source != null && CrewSource.IsPartTargeted(source);
        if (!sinkBound && !sourceBound) return Outcome.Original;

        // Preserve valid incumbents, including operators temporarily waiting for supplies.
        foreach (var person in job.AssignedCrew)
        {
            if (person.Job != job || !job.IsValidFor(person) ||
                !job.GetPriority(person, true).HasValue) return Outcome.Original;
            Selected.Add(person);
        }
        if (Selected.Count == desired) return Outcome.Stable;
        if (!job.GetSearchOrigin(out var origin, out _, helpers) ||
            origin is not { } location || location.Ship != ship ||
            (location.ShipCell == null && location.Part == null)) return Outcome.Original;
        var rect = location.ShipCell is { } cell
            ? new IntRect(cell, IntVector2.One) : location.Part!.PhysicalRect;

        if (sinkBound) AddBound(job, sink);
        if (sourceBound && source != sink) AddBound(job, source!);
        if (!Pick(ship, rect, desired)) return Outcome.Original;
        if (Selected.Count < desired)
        {
            scores.Clear();
            foreach (var person in ship.Crew.Assigned)
                if (person.CrewSource?.TargetedParts == null) Consider(job, person);
            if (!Pick(ship, rect, desired)) return Outcome.Original;
        }
        if (Selected.Count < job.MinAssignedCrew || Selected.Count == job.AssignedCrew.Count)
            return Outcome.Waiting;
        return Outcome.Filled;
    }

    private void AddBound(Job job, Part part)
    {
        foreach (var quarters in CrewSource.GetPartTargeters(part))
            foreach (var person in quarters.AssignedCrew)
                Consider(job, person);
    }

    private void Consider(Job job, CrewSoul person)
    {
        Checked++;
        if (person.Job is not (null or IdleJob) || person.CurrentShip != job.Ship ||
            person.ShipCrew == null || person.CarriedResource.Quantity != 0 || scores.ContainsKey(person))
            return;
        if (job.GetPriority(person) is int priority && job.IsValidFor(person))
            scores.Add(person, priority);
    }

    // A single reverse search for each pool, with the game's own directional traffic costs.
    // Equal priority retains discovery order. On a truncated search defer to the engine.
    private bool Pick(Ship ship, IntRect rect, int desired)
    {
        if (scores.Count == 0) return true;
        int top = int.MinValue;
        foreach (int score in scores.Values) top = Math.Max(top, score);
        reachable.Clear();
        int needed = desired - Selected.Count;
        Searches++;
        int seen = 0;
        foreach (var (body, _) in ship.Paths.SearchCrewFrom(rect, true, 256))
        {
            var person = body.Soul;
            if (!scores.TryGetValue(person, out int score) || reachable.Contains(person)) continue;
            seen++;
            int index = reachable.Count;
            while (index > 0 && scores[reachable[index - 1]] < score) index--;
            if (index < needed)
            {
                reachable.Insert(index, person);
                if (reachable.Count > needed) reachable.RemoveAt(needed);
            }
            if (seen == scores.Count || (reachable.Count == needed && scores[reachable[^1]] == top))
            {
                Selected.AddRange(reachable);
                return true;
            }
        }
        if (ship.Paths.DidReachMaxIterations) return false;
        Selected.AddRange(reachable);
        return true;
    }
}
