using HarmonyLib;
using System.Reflection;
using System.Reflection.Emit;
using Halfling.Geometry;
using Cosmoteer.Data;
using Cosmoteer.Simulation.Doodads;
using Cosmoteer.Generators.Simulation;
namespace CloudCrew;
internal static partial class Freight{
 [ThreadStatic] static int reused,computed;
 // During one parallel read-only search, the obstacle snapshot and rule tags are immutable.
 struct Last<T> where T:struct {
   internal SimDoodadsManager? Manager; internal T Shape;internal HashSet<ID<SimObjectSpawner>>? Tags;internal float Buffer;internal bool Result;
   internal bool Match(SimDoodadsManager owner,T shape,HashSet<ID<SimObjectSpawner>>? tags,float buffer)=>
     ReferenceEquals(owner,Manager)&&ReferenceEquals(tags,Tags)&&Buffer==buffer&&EqualityComparer<T>.Default.Equals(shape,Shape);
 }
 static class Cache<T> where T:struct{[ThreadStatic]internal static Last<T> last;}
 static void ResetLocations(){
   Cache<Circle>.last=default;Cache<Vector2>.last=default;
 }
 static bool Avoid<T>(SimDoodadsManager owner,T loc,HashSet<ID<SimObjectSpawner>>? tags,float buffer) where T:struct,IShapeMethods<Circle>{
   if(!active||focus==null||depth!=1)return owner.ShouldAvoidLocation(loc,tags,buffer);
   ref var c=ref Cache<T>.last;
   if(c.Match(owner,loc,tags,buffer)){reused++;return c.Result;}
   bool answer=owner.ShouldAvoidLocation(loc,tags,buffer);computed++;
   c=new Last<T>{Manager=owner,Shape=loc,Tags=tags,Buffer=buffer,Result=answer};
   return answer;
 }
 static IEnumerable<CodeInstruction> Locations(IEnumerable<CodeInstruction> instructions){
   var code=instructions.ToList();int count=0;
   foreach(var ci in code){
     if(ci.opcode!=OpCodes.Callvirt||ci.operand is not MethodInfo m||m.Name!="ShouldAvoidLocation"||
         m.DeclaringType!=typeof(SimDoodadsManager)||m.GetParameters().Length!=3)continue;
     var arg=m.GetGenericArguments().Single();
     if(arg!=typeof(Circle)&&arg!=typeof(Vector2))continue;
     ci.opcode=OpCodes.Call;ci.operand=AccessTools.Method(typeof(Freight),nameof(Avoid)).MakeGenericMethod(arg);count++;
   }
   if(count!=2)throw new InvalidOperationException("Location check mismatch "+count);
   return code;
 }
}
