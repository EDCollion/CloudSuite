// CloudSuite | 坠云阁主 | ChatGPT-assisted design, implementation, tests and documentation.
using System.Reflection;
namespace CloudSuite;
public static class Bootstrap {
 public const string Id="cloudsuite.performance";
 static int started;
 internal static bool Glow,Network,Exchange,Steam,Diagnostics;
 internal static volatile int Interval=100;
 static readonly string log=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CloudSuite.log");
 static void Log(string text){try{if(File.Exists(log)&&new FileInfo(log).Length>1024*1024)File.Move(log,log+".previous",true);File.AppendAllText(log,$"{DateTime.Now:s} {text}\n");}catch{}}
 static void Live(string id,IReadOnlyDictionary<string,string> values){
   if(id!=Id)return;
   Interval=values.TryGetValue("beamInterval",out var raw)&&int.TryParse(raw,out int n)&&n>=50&&n<=500&&n%50==0?n:100;
 }
 static IReadOnlyDictionary<string,string> Read(){
   foreach(var a in AppDomain.CurrentDomain.GetAssemblies()){
    var api=a.GetType("ModDeck.ModDeckApi");if(api==null)continue;
    try{
     var settings=(IReadOnlyDictionary<string,string>?)api.GetMethod("GetAll",new[]{typeof(string)})?.Invoke(null,new object[]{Id});
     if(settings==null)continue;
     Log("ModDeck GetAll keys="+settings.Count);
     try{api.GetEvent("Changed")?.AddEventHandler(null,(Action<string,IReadOnlyDictionary<string,string>>)Live);}catch(Exception e){Log("Changed unavailable "+e.GetType().Name);}
     return settings;
    }catch(Exception e){Log("ModDeck read failed "+e.GetType().Name);}
   }
   Log("Using defaults; no readable ModDeck API");return new Dictionary<string,string>();
 }
 public static void GameLoadInitializer(){
   if(Interlocked.Exchange(ref started,1)!=0)return;
   if(typeof(Cosmoteer.Ships.Parts.PartRules).Assembly.ManifestModule.ModuleVersionId!=Guid.Parse("fd7c0bba-64d3-40b4-a571-bf8b34eb4277")){Log("Unsupported game build");return;}
   var cfg=Read();Live(Id,cfg);
   bool Flag(string key,bool def=false)=>cfg.TryGetValue(key,out var s)&&bool.TryParse(s,out var b)?b:def;
   if(!Flag("enabled",true)){Log("Disabled by ModDeck");return;}
   Diagnostics=Flag("profiler");Network=Flag("network");Glow=Flag("glowOff");Steam=Network&&Flag("steamOff");Exchange=Flag("exchange");
   void Load(string label,bool on,Action install){
     if(!on)return;
     try{install();Log("Requested "+label);}catch(Exception e){Log("Failed "+label+" "+e.GetType().Name);}
   }
   Log($"0.9.0 network={Network} glowOff={Glow} steamOff={Steam} exchange={Exchange} interval={Interval}");
   Load("Crew",Flag("crew",true),CloudCrew.Entry.InstallModule);
   Load("Logistics",Flag("logistics",true),CloudLogistics.Entry.InstallModule);
   Load("Build",Flag("build",true),CloudBuild.Entry.InstallModule);
   Load("Parts",Flag("parts",true),CloudParts.Entry.InstallModule);
   Load("Heat",Network||Glow||Exchange,CloudHeat.Entry.InstallModule);
   Load("Beam",Flag("beam"),CloudBeam.Entry.InstallModule);
   Load("Profiler",Diagnostics,CloudProfiler.Entry.InstallModule);
 }
}
