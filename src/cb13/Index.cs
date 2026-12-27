using System.Runtime.CompilerServices;
using System.Diagnostics;
using HarmonyLib;
using Cosmoteer.Ships.Parts;
using Cosmoteer.Ships.Construction;
using M=Cosmoteer.Ships.Construction.ConstructionManager;
namespace CloudBuild;
public static partial class Entry {
 [UnsafeAccessor(UnsafeAccessorKind.Field,Name="_partAdds")] static extern ref Dictionary<PartInfo,QueuedPartConstruction> Adds(M manager);
 [UnsafeAccessor(UnsafeAccessorKind.Field,Name="_partRemoves")] static extern ref Dictionary<Part,QueuedPartDeconstruction> Removes(M manager);
 sealed class Index {
   public int adds,removes,build,tear,busy;
   public bool valid;
   public bool Matches(M m)=>valid && adds==m.QueuedPartConstructions.Count && removes==m.QueuedPartDeconstructions.Count && build>=0 && tear>=0 && build<=adds && tear<=removes;
   public void Rebuild(M m){
     valid=false;build=tear=0;
     foreach(var q in m.QueuedPartConstructions)if(Temp(q.Part))build++;
     foreach(var d in m.QueuedPartDeconstructions)if(d.Part.Rules.IsUnderlying)tear++;
     adds=m.QueuedPartConstructions.Count;removes=m.QueuedPartDeconstructions.Count;
     valid=true;Interlocked.Increment(ref rebuilds);
   }
 }
 static bool Temp(PartInfo p)=>p.Rules.TempConstructionPartPerTile!=default;
 static readonly ConditionalWeakTable<M,Index> indexes=new();
 static long rebuilds,emptyPass,buildPass,tearPass,fallback,faults;
 static void Fault(Exception e){if(Interlocked.Increment(ref faults)==1)Log("index fallback "+e);}
 struct Change {public Index? index;public int a,d;public bool relevant;}
 // Lazy bootstrap. A nested mutation invalidates the outer delta.
 static void Enter(M m,int a,int d,ref Change c){
   if(!indexes.TryGetValue(m,out var x))x=indexes.GetValue(m,static _=>new Index());
   c.index=x;c.a=a;c.d=d;
   if(++x.busy!=1||!x.Matches(m))x.valid=false;
 }
 static void Put(M __instance,QueuedPartConstruction __0,out Change __state){
   __state=default;try{Enter(__instance,1,0,ref __state);if(__state.index!.valid)__state.relevant=Temp(__0.Part);}catch(Exception e){Bad(__state,e);}
 }
 static void Drop(M __instance,PartInfo __0,out Change __state){
   __state=default;try{Enter(__instance,-1,0,ref __state);if(__state.index!.valid&&Adds(__instance).TryGetValue(__0,out var q))__state.relevant=Temp(q.Part);}catch(Exception e){Bad(__state,e);}
 }
 static void PutD(M __instance,QueuedPartDeconstruction __0,out Change __state){
   __state=default;try{Enter(__instance,0,1,ref __state);if(__state.index!.valid)__state.relevant=__0.Part.Rules.IsUnderlying;}catch(Exception e){Bad(__state,e);}
 }
 static void DropD(M __instance,Part __0,out Change __state){
   __state=default;try{Enter(__instance,0,-1,ref __state);if(__state.index!.valid)__state.relevant=__0.Rules.IsUnderlying;}catch(Exception e){Bad(__state,e);}
 }
 static void Bad(Change c,Exception e){if(c.index!=null)c.index.valid=false;Fault(e);}
 static void Finish(M __instance,Change __state,Exception? __exception){
   var x=__state.index;if(x==null)return;
   try{
     if(__exception!=null||!x.valid||x.busy!=1){x.valid=false;return;}
     x.adds+=__state.a;x.removes+=__state.d;
     if(__state.relevant){x.build+=__state.a;x.tear+=__state.d;}
     if(!x.Matches(__instance))x.valid=false;
   }catch(Exception e){Bad(__state,e);}finally{x.busy--;}
 }
 static bool Under(M __instance,out long __state){
   __state=Stopwatch.GetTimestamp();Interlocked.Increment(ref underlying);
   if(depth!=0)pool?.Reset();
   try{
     var x=indexes.GetValue(__instance,static _=>new Index());
     if(x.busy!=0){Interlocked.Increment(ref fallback);return true;}
     if(!x.Matches(__instance))x.Rebuild(__instance);
     if(!x.Matches(__instance)||x.adds!=Adds(__instance).Count||x.removes!=Removes(__instance).Count){
       x.valid=false;Interlocked.Increment(ref fallback);return true;
     }
     if(x.build!=0){Interlocked.Increment(ref buildPass);return true;}
     if(x.tear!=0){Interlocked.Increment(ref tearPass);return true;}
     Interlocked.Increment(ref emptyPass);return false;
   }catch(Exception e){Fault(e);Interlocked.Increment(ref fallback);return true;}
 }
 static void UnderEnd(long __state){if(__state!=0)Interlocked.Add(ref ums,Stopwatch.GetTimestamp()-__state);}
}
