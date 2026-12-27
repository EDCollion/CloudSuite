using Cosmoteer.Ships.Parts.Weapons;
using Cosmoteer.Ships.Parts.Construction;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Globalization;
using HarmonyLib;
namespace CloudProfiler;
public static partial class Entry
{
    const string Id="cloudsuite.cloudprofiler";
    static readonly string FileName=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CloudProfiler.log");
    static readonly Dictionary<MethodBase,Stat> methods=new();
    static readonly Dictionary<(int,int),Stat> stages=new();
    static readonly List<Stat> stats=new();
    static readonly Stat frame=new("Frame.interval");
    static readonly object io=new();
    static readonly List<double> intervals=new(512);
    static long previousDraw,previousWindow;
    static int started,busy,failed;
    static Timer? timer;
    static int[] collections=new int[3];
    static long allocated;
    static volatile bool ready;
    static double Ms(long t)=>t*1000d/Stopwatch.Frequency;
    sealed class Stat(string label)
    {
        internal string Name=>label;
        long calls,total,max;
        internal void Add(long dt){
            lock(this){calls++;total+=dt;if(dt>max)max=dt;}
        }
        internal Row Drain(){
            lock(this){var row=new Row(label,calls,Ms(total),Ms(max));calls=total=max=0;return row;}
        }
    }
    readonly record struct Row(string Name,long Calls,double Total,double Peak);
    readonly record struct SpanTime(Stat? Target,long Start,Stat? Extra=null,int Collections=-1,long Allocation=-1,bool Root=false);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,Stat> ships=new();
    static readonly Stat gcCull=New("CullShips.withGC");
    static void ShipStart(Cosmoteer.Ships.Rendering.ShipRenderer __instance,MethodBase __originalMethod,out SpanTime __state){
        Start(__originalMethod,out __state);
        if(__state.Target==null)return;
        try{
            var ship=__instance.Ship;
            var name=ship.IsLocalPlayerShip?ship.Metadata.PlainShipName.Replace(",","_").Replace("\n"," ").Replace("\r"," "):"NPC";
            __state=__state with {Extra=ships.GetOrAdd(__originalMethod.Name+"|"+name,static k=>new Stat(k))};
        }catch{}
    }
    static void Log(string text){
        try{lock(io){
            if(File.Exists(FileName)&&new FileInfo(FileName).Length>32*1024*1024)File.Move(FileName,FileName+".previous",true);
            File.AppendAllText(FileName,DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff")+" "+text+"\n");}}
        catch(Exception){}
    }
    static long ns,progress;
    static readonly Stat[] beams={New("Beam.ManipulatorLocal"),New("Beam.ManipulatorOther"),New("Beam.Mining"),New("Beam.Tractor"),New("Beam.Other")};
    static void BeamStart(BeamEmitter __instance,out SpanTime __state){
        __state=default;
        if(!ready)return;
        var p=__instance.Part;
        var id=p?.Rules.ID.ToString()??"";
        int i=id=="cosmoteer.manipulator_beam_emitter"?(p?.Ship?.IsLocalPlayerShip==true?0:1):
            id.Contains("mining_laser")?2:id.Contains("tractor_beam")?3:4;
        __state=new(beams[i],Stopwatch.GetTimestamp());
    }
    static class Metrics{
        public static void Tick(Cosmoteer.Simulation.SimRoot __instance){
            Interlocked.Add(ref ns,(long)Math.Round(__instance.FixedUpdater.Interval.Seconds*1e9));
        }
        public static void Before(PartConstructionTracker __instance,out float __state){
            __state=__instance.Ship?.IsLocalPlayerShip==true?__instance.Progress:float.NaN;
        }
        public static void After(PartConstructionTracker __instance,float __state){
            float delta=__instance.Progress-__state;
            if(delta>0)Interlocked.Add(ref progress,(long)Math.Round(delta*1e9));
        }
    }
    static void Start(MethodBase __originalMethod,out SpanTime __state){
        __state=ready && methods.TryGetValue(__originalMethod,out var s)?new(s,Stopwatch.GetTimestamp()):default;
    }
    static void DrawStart(MethodBase __originalMethod,out SpanTime __state){
        Start(__originalMethod,out __state);
        if(__state.Target==null)return;
        long now=__state.Start,old=Interlocked.Exchange(ref previousDraw,now);
        if(old>0 && now>old){
            frame.Add(now-old);
            lock(intervals) intervals.Add(Ms(now-old));
        }
    }
    static void Stage(int family,int bucket,out SpanTime state){
        state=default;
        if(!ready)return;
        if(!stages.TryGetValue((family,bucket),out var s))s=stages[(family,int.MinValue)];
        state=new(s,Stopwatch.GetTimestamp(),Allocation:GC.GetAllocatedBytesForCurrentThread(),Root:family<2);Trace.Root(family,bucket);
    }
    static void Fixed(int __0,out SpanTime __state)=>Stage(0,__0,out __state);
    static void Update(int __0,out SpanTime __state)=>Stage(1,__0,out __state);
    static void Draw(int __3,out SpanTime __state){Stage(2,__3,out __state);if(__3==-1002)__state=__state with {Collections=GC.CollectionCount(0)};}
    static void End(SpanTime __state){
        if(__state.Root)Trace.Close();
        if(__state.Target is {} s){
            long dt=Stopwatch.GetTimestamp()-__state.Start;s.Add(dt);__state.Extra?.Add(dt);
            if(__state.Allocation>=0){
                long delta=GC.GetAllocatedBytesForCurrentThread()-__state.Allocation;
                if(delta>0)Interlocked.Add(ref phaseAlloc.GetOrAdd(s,static _=>new()).bytes,delta);
            }
            if(__state.Collections>=0&&GC.CollectionCount(0)!=__state.Collections)gcCull.Add(dt);
        }
    }
    static Stat New(string name){var s=new Stat(name);stats.Add(s);return s;}
    static void Bind(Harmony h,Type? type,string method,string label,string pre=nameof(Start)){
        try{
            var target=type?.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance|BindingFlags.DeclaredOnly)
                .Where(m=>m.Name==method && !m.ContainsGenericParameters && m.GetMethodBody()!=null)
                .OrderByDescending(m=>m.GetMethodBody()!.GetILAsByteArray()!.Length).FirstOrDefault()
                ??throw new MissingMethodException(label);
            methods.Add(target,New(label));
            h.Patch(target,prefix:new HarmonyMethod(typeof(Entry),pre){priority=Priority.First},
                postfix:new HarmonyMethod(typeof(Entry),nameof(End)){priority=Priority.Last});
            Log($"hook {label} {target.DeclaringType?.FullName}.{target.Name} args={target.GetParameters().Length}");
        }catch(Exception e){failed++;Log($"skip {label} {e.GetBaseException().Message}");}
    }
    internal static void InstallModule(){
        if(Interlocked.Exchange(ref started,1)!=0)return;
        try{
            var game=Assembly.Load("Cosmoteer");
            Log("CloudProfiler 0.5.1 start build="+game.ManifestModule.ModuleVersionId);
            if(game.ManifestModule.ModuleVersionId!=Guid.Parse("fd7c0bba-64d3-40b4-a571-bf8b34eb4277")){Log("Unsupported build");return;}
            var h=new Harmony(Id);
            Type? T(string n)=>game.GetType("Cosmoteer."+n);
            string[] tags={"Fixed","Update","Render"};
            string[] types={"FixedUpdateBuckets","UpdateBuckets","RenderBuckets"};
            for(int i=0;i<3;i++){
                stages[(i,int.MinValue)]=New(tags[i]+".Other");
                foreach(var f in T(types[i])!.GetFields(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic))
                    if(f.IsLiteral && f.FieldType==typeof(int) && f.GetRawConstantValue() is int id && !stages.ContainsKey((i,id)))
                        stages[(i,id)]=New(tags[i]+"."+f.Name);
            }
            Bind(h,T("Game.GameRoot"),"Draw","Frame.Draw",nameof(DrawStart));
            Bind(h,T("Game.GameRoot"),"Update","Frame.Update");
            var sim=T("Simulation.SimRoot");
            Bind(h,sim,"FixedUpdateForBucket","Fixed.phase",nameof(Fixed));
            Bind(h,sim,"UpdateForBucket","Update.phase",nameof(Update));
            Bind(h,sim,"DrawForBucket","Render.phase",nameof(Draw));
            void Hooks(string type,string names){
                foreach(string n in names.Split(' ',StringSplitOptions.RemoveEmptyEntries))
                    Bind(h,T(type),n,type.Split('.').Last()+"."+n);
            }
            Hooks("Simulation.SimRoot","Update Draw FixedUpdate UpdatePhysics ExecuteQueued");
            Hooks("Simulation.SimShipsManager","FixedUpdate");
            Hooks("Modes.Career.CareerSimModeManager","FixedUpdate");
            Hooks("Ships.AI.ShipAI","FixedUpdate");
            Hooks("Ships.Crew.Jobs.JobManager","AssignFoundCrewToJobs");
            Hooks("Ships.Crew.ShipCrewManager","FixedUpdate UpdateCrewJobs UpdateCrewAsync UpdateCrewPostMovement");
            Hooks("Crew.SimCrewManager","FixedUpdateSpaceCrew");
            Hooks("Ships.Crew.Pathing.PathManager","FindPath UpdateCosts RemovePaths");
            Hooks("Ships.Crew.Pathing.PathContiguityManager","UpdateContiguity");
            Hooks("Ships.Construction.ConstructionManager","FixedUpdate RefreshAll RefreshPartRect QueueConstructPart QueueDeconstructPart");
            Hooks("Ships.Parts.Construction.PartConstructionTracker","DoConstruction");
            Hooks("Ships.Parts.Construction.PartRepairTracker","DoRepair");
            Hooks("Ships.Crew.Jobs.ConstructPartJob","GetOrCreatePart");
            Hooks("Ships.Crew.Jobs.SalvageJob","OnCrewArrived OnPartSalvaged");
            Hooks("Ships.Parts.PartsManager","AddPart RemovePart");
            Hooks("Ships.Resources.ResourceManager","SearchForSources UpdateSinkJobsAsync TransferConstructionResourcesTo SpendConstructionResources");
            Hooks("Ships.Statuses.ShipStatusManager","FixedUpdate");
            Hooks("Ships.Statuses.StatusValueRegulator","DoCellBehaviour");
            Hooks("Ships.Parts.Resources.ResourceConverter+ResourceConverterManager","FixedUpdate");
            Hooks("Ships.Parts.Logic.PartTimer+PartTimerManager","FixedUpdate");
            Hooks("Ships.Parts.PartsManager+FixedUpdateCallbacks","FixedUpdate");
            Hooks("Ships.Networks.PartNetworkResourceInput","AddResources");
            Hooks("Ships.Networks.PartNetworkResourceOutput","AddResources");
            Hooks("Ships.Rendering.ShipRenderer","DrawStage RegisterGeometryRefresh");
            foreach(var n in new[]{"Draw","RefreshGeometry","SetupRoofRendering"})
                Bind(h,T("Ships.Rendering.ShipRenderer"),n,"ShipRenderer."+n,nameof(ShipStart));
            Hooks("Ships.Paint.DecalsManager","OnPartAdded OnPartRemoved CreatePrimitive");
            Hooks("Ships.Blueprints.Graphics.BlueprintRenderer","RefreshGeometry");
            Hooks("Ships.Repairs.Graphics.RedprintRenderer","RefreshGeometry");
            Hooks("Simulation.SimRenderManager","OnCullOutOfSight");
            foreach(var n in new[]{"Ships.Parts.Graphics.PartBlendSprite","Ships.Parts.Graphics.PartBlendSpriteGrid","Ships.Parts.ExternalWallsManager","Ships.Crew.ShipCrew"})
                Bind(h,T(n),"Cosmoteer.Ships.Rendering.IGeometryRefreshable.RefreshGeometry",n+".Geometry");
            Bind(h,T("Ships.Parts.Weapons.BeamEmitter"),"Cosmoteer.Ships.Parts.Weapons.WeaponManager.IBeamEmitterMembers.DoEmitBeam","Beam.emit",nameof(BeamStart));
            Hooks("Ships.Parts.Weapons.WeaponManager","EmitBeams");
            Hooks("Ships.Parts.Weapons.BeamEmitter","GetHitInfo UpdateMediaNodes DoHitEffect");
            Hooks("Crew.SpaceCrew","RenewSalvageBeams RenewConstructionBeams");
            Hooks("Simulation.HitEffects.CollectNuggetEffectRules","DoEffect TransferToSink");
            Hooks("Simulation.HitEffects.MoveCrewEffectRules","DoEffect");
            h.Patch(methods.Single(x=>x.Key.DeclaringType==sim&&x.Key.Name=="FixedUpdate").Key,
                postfix:new HarmonyMethod(typeof(Metrics),"Tick"));
            h.Patch(methods.Keys.Single(x=>x.Name=="DoConstruction"),new HarmonyMethod(typeof(Metrics),"Before"),new HarmonyMethod(typeof(Metrics),"After"));
            Details(h); Log(Trace.Install(h,game));
            previousWindow=Stopwatch.GetTimestamp();allocated=GC.GetTotalAllocatedBytes(false);
            for(int i=0;i<3;i++)collections[i]=GC.CollectionCount(i);
            Log($"active details={additional} hooked={methods.Count-failed} skipped={failed} window=5s; inclusive elapsed times; do not sum nested or parallel scopes");
            ready=true;
            timer=new Timer(Report,null,5000,5000);
        }catch(Exception e){Log("Initialization failed "+e);}
    }
    static void Report(object? _){
        if(Interlocked.Exchange(ref busy,1)!=0)return;
        try{
            long now=Stopwatch.GetTimestamp();double seconds=Ms(now-previousWindow)/1000;previousWindow=now;
            var rows=stats.Concat(ships.Values).Concat(parts.Values).Select(s=>s.Drain()).Where(s=>s.Calls>0).OrderByDescending(s=>s.Total).ToList();
            if(rows.Count==0)return;
            double p95=0;
            lock(intervals){if(intervals.Count>0){intervals.Sort();p95=intervals[(int)Math.Ceiling(intervals.Count*.95)-1];intervals.Clear();}}
            var f=frame.Drain();rows.Insert(0,f);
            long draws=rows.FirstOrDefault(r=>r.Name=="Frame.Draw").Calls;
            long fixeds=rows.FirstOrDefault(r=>r.Name=="SimRoot.FixedUpdate").Calls;
            long bytes=GC.GetTotalAllocatedBytes(false);
            var sb=new StringBuilder(6000);
            sb.Append(FormattableString.Invariant($"window_s={seconds:F3} draw_hz={draws/seconds:F2} frame_p95_ms={p95:F2} ticks={fixeds} alloc_MiB={(bytes-allocated)/1048576d:F2}"));
            double elapsed=Interlocked.Exchange(ref ns,0)/1e9;
            double built=Interlocked.Exchange(ref progress,0)/1e9;
            sb.Append(FormattableString.Invariant($" sim_s={elapsed:F4} sim_x={elapsed/seconds:F3} build_progress_s={built/seconds:F5}"));
            allocated=bytes;
            for(int i=0;i<3;i++){int n=GC.CollectionCount(i);sb.Append($" GC{i}={n-collections[i]}");collections[i]=n;}
            sb.AppendLine("\nname,calls,total_ms,avg_ms,max_ms,ms_per_draw");
            foreach(var a in rows)if(a.Calls>0)
                sb.AppendLine(FormattableString.Invariant($"{a.Name},{a.Calls},{a.Total:F3},{a.Total/a.Calls:F5},{a.Peak:F3},{(draws==0?double.NaN:a.Total/draws):F3}"));
            FlushDetail(sb);Trace.Report(sb);Log(sb.ToString());
        }catch(Exception e){Log("Report failed "+e.Message);}
        finally{Volatile.Write(ref busy,0);}
    }
}
