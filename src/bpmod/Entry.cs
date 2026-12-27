using HarmonyLib;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Cosmoteer.Ships.Parts.Logic;
using Cosmoteer.Ships.Parts;
using Cosmoteer.Game;
using Cosmoteer.Data;

namespace CloudParts;
public static class Entry {
 static int started;
 static readonly string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CloudParts.log");
 static void Log(string s){try{File.AppendAllText(path,$"{DateTime.Now:s} {s}\n");}catch{}}
 // Weak keys ensure the delegate (which holds the component) dies with its owner.
 static class Readers<T,D> where D:Delegate {
    static readonly MethodInfo getter=AccessTools.DeclaredMethod(typeof(T),"GetToggleMode");
    static readonly ConditionalWeakTable<object,D> table=new();
    internal static D For(object owner)=>table.GetValue(owner,static k=>getter.CreateDelegate<D>(k));
 }
 static D Reader<T,D>(object owner) where D:Delegate=>Readers<T,D>.For(owner);
 static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions){
   var code=instructions.ToList();int edits=0;
   for(int i=0;i+1<code.Count;i++){
     var a=code[i];var b=code[i+1];
     if(a.opcode!=OpCodes.Ldftn||a.operand is not MethodInfo m||m.Name!="GetToggleMode"||
        b.opcode!=OpCodes.Newobj||b.operand is not ConstructorInfo ci||!typeof(Delegate).IsAssignableFrom(ci.DeclaringType))continue;
     a.opcode=OpCodes.Call;a.operand=AccessTools.Method(typeof(Entry),nameof(Reader)).MakeGenericMethod(m.DeclaringType!,ci.DeclaringType!);
     b.opcode=OpCodes.Nop;b.operand=null;edits++;
   }
   if(edits!=1)throw new InvalidOperationException("Toggle reader mismatch "+edits);
   return code;
 }
 // Re-evaluate every toggle on every call, in the same order, without per-call LINQ closures.
 static bool Multi(PartMultiToggleRules __instance,PartRules __0,Func<ID<PartToggleGuiRules>,int?> __1,ref bool __result){
   if(__0==null||__1==null)return true;
   var items=__instance.Toggles;var mode=__instance.Mode;
   if(items==null||mode is not (MultiToggleMode.Any or MultiToggleMode.All or MultiToggleMode.None or MultiToggleMode.One))return true;
   bool flag=mode is MultiToggleMode.All or MultiToggleMode.None;
   foreach(var r in items){
     if(!__0.ComponentsByID.TryGetValue(r.Toggle.ID,out var rule)||rule is not IBlueprintComponentToggle toggle)return true;
     bool yes=toggle.IsBlueprintToggleOn(__0,__1)!=r.Invert;
     if(mode==MultiToggleMode.All){if(!yes){flag=false;break;}}
     else if(yes){
       if(mode==MultiToggleMode.One&&!flag){flag=true;continue;}
       flag=mode==MultiToggleMode.Any;break;
     }
   }
   __result=flag!=__instance.Invert;return false;
 }
 internal static void InstallModule(){
   if(Interlocked.Exchange(ref started,1)!=0)return;
   var game=typeof(PartRules).Assembly;
   if(game.ManifestModule.ModuleVersionId!=Guid.Parse("fd7c0bba-64d3-40b4-a571-bf8b34eb4277")){Log("Unsupported game build");return;}
   var h=new Harmony("cloudsuite.cloudparts");
   int count=0;
   foreach(var (n,m) in new[]{("Source.Ships.Blueprints.BaseBlueprintPartNetworkPort","UpdateOperational"),("Ships.Blueprints.Logic.BlueprintPartNetworkToggle","UpdateToggleFromRules"),("Ships.Blueprints.Logic.Values.BlueprintPartStatProvider","UpdateOperational")}){
     try{var t=game.GetType("Cosmoteer."+n,true)!;
       h.Patch(AccessTools.DeclaredMethod(t,m),transpiler:new HarmonyMethod(typeof(Entry),nameof(Rewrite)));count++;
     }catch(Exception e){Log($"skip {n}: {e}");}
   }
   try{h.Patch(AccessTools.DeclaredMethod(typeof(PartMultiToggleRules),"IsBlueprintToggleOn"),prefix:new HarmonyMethod(typeof(Entry),nameof(Multi)));count++;}
   catch(Exception e){Log("skip multi "+e);}
   Log($"CloudParts 0.1.0 hooks={count}/4; live blueprint reads");
 }
}
