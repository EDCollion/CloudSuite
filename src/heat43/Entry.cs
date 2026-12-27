using Cosmoteer.Ships.Networks;
using HarmonyLib;
namespace CloudHeat;
public static class Entry
{
    static int started,hits,errors;
    static readonly object io=new();
    internal static void Log(string text)
    {
        try { lock(io){
            var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CloudHeat.log");
            if(File.Exists(path)&&new FileInfo(path).Length>=8*1024*1024)File.Move(path,path+".previous",true);
            File.AppendAllText(path,$"{DateTime.Now:s} {text}\n");
        }}
        catch (Exception) { }
    }
    internal static void InstallModule()
    {
        if (Interlocked.Exchange(ref started,1)!=0) return;
        try {
            var t=typeof(PartNetworkValueReceiver);
            if(t.Module.ModuleVersionId != Guid.Parse("fd7c0bba-64d3-40b4-a571-bf8b34eb4277"))
            { Log("Unsupported game build, skipped"); return; }
            if(CloudSuite.Bootstrap.Glow)new Harmony("cloudsuite.cloudheat").Patch(AccessTools.DeclaredMethod(t,"OnNetworkRegistered",Type.EmptyTypes),
                prefix:new HarmonyMethod(typeof(Entry),nameof(Before)));
            Log("CloudHeat initialized; settings in CloudSuite.log");
            if(CloudSuite.Bootstrap.Network)Cooling.Install();
            if(CloudSuite.Bootstrap.Exchange)Exchange.Install();
            if(CloudSuite.Bootstrap.Network&&CloudSuite.Bootstrap.Diagnostics)Telemetry.Start();
        } catch(Exception e){ Log("Patch failed: "+e); }
    }
    internal static bool Match(string part,string id) =>
        id.Equals("NetworkAverageThermalDissipationLoadValue",StringComparison.OrdinalIgnoreCase)
        && part.ToLowerInvariant() is "cosmoteer.heat_pipe_adaptive" or "cosmoteer.heat_pipe_crossing" or "cosmoteer.heat_exchanger" or "cosmoteer.heat_pipe_adaptive_structure";
    // Only skip subscribing a fresh vanilla visual receiver. Its float stays at zero.
    internal static bool Before(PartNetworkValueReceiver __instance)
    {
        try {
            if (__instance.Part is null) return true;
            string part=__instance.Part.Rules.ID.ToString();
            string id=__instance.Rules.ID.ToString();
            if(!Match(part,id)) return true;
            int n=Interlocked.Increment(ref hits);
            if(n==1 || n%500==0) Log($"Glow subscriptions skipped={n} latest={part}");
            return false;
        } catch(Exception e){ if(Interlocked.Exchange(ref errors,1)==0) Log("Vanilla fallback: "+e); return true; }
    }
}
