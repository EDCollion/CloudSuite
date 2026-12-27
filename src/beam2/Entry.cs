using Cosmoteer.Ships;
using Cosmoteer.Ships.Parts;
using Cosmoteer.Ships.Parts.Weapons;
using Cosmoteer.Simulation;
using Halfling;
using Halfling.Geometry;
using Halfling.Graphics;
using HarmonyLib;
using System.Runtime.CompilerServices;
namespace CloudBeam;
public static class Entry {
 static int started,configured,disabled,drawError;
 static long direct,lines;
 static readonly string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CloudBeam.log");
 static void Log(string s){try{File.AppendAllText(path,$"{DateTime.Now:s} {s}\n");}catch{}}
 static Func<Emitter,bool,bool,ITarget?> target=null!;
 static readonly ConditionalWeakTable<BeamEmitter,Marker> enabled=new();
 sealed class Marker {}
 record struct Stroke(Vector2 A,Vector2 B,int Tick,Ship Owner);
 sealed class Batch {
  public Dictionary<BeamEmitter,Stroke> Live=new();
  public List<BeamEmitter> Remove=new();
  public List<Stroke> View=new();
  public long Last=-1000;
 }
 static readonly ConditionalWeakTable<SimRoot,Batch> batches=new();
 internal static void InstallModule(){
  if(Interlocked.Exchange(ref started,1)!=0)return;
  var h=new Harmony("cloudsuite.cloudbeam");
  try{
   if(typeof(BeamEmitter).Module.ModuleVersionId!=Guid.Parse("fd7c0bba-64d3-40b4-a571-bf8b34eb4277")){Log("Unsupported build");return;}
   target=AccessTools.DeclaredMethod(typeof(Emitter),"GetFireTarget").CreateDelegate<Func<Emitter,bool,bool,ITarget?>>();
   h.Patch(AccessTools.DeclaredMethod(typeof(SimOverlayRenderer),"OnDrawOverlays"),prefix:new HarmonyMethod(typeof(Entry),nameof(Draw)));
   h.Patch(AccessTools.DeclaredMethod(typeof(BeamEmitter),"GetHitInfo"),prefix:new HarmonyMethod(typeof(Entry),nameof(Hit)){priority=Priority.Normal});
   h.Patch(AccessTools.DeclaredMethod(typeof(BeamEmitter),"OnAddedToPart4"),postfix:new HarmonyMethod(typeof(Entry),nameof(Attach)));
   Log("CloudBeam 0.2.0 active");
  }catch(Exception e){disabled=1;Log("Patch failed "+e);}
 }
 internal static bool Eligible(string id,bool fl,bool fh,bool nl,bool nh)=>
  id.Equals("cosmoteer.manipulator_beam_emitter",StringComparison.OrdinalIgnoreCase)&&!(fl||fh||nl||nh);
 static void Attach(BeamEmitter __instance,Part __0){
  if(disabled!=0)return;
  var r=__instance.Rules;
  if(!Eligible(__0.Rules.ID.ToString(),r.FriendlyShipLowCollisions,r.FriendlyShipHighCollisions,r.NonFriendlyShipLowCollisions,r.NonFriendlyShipHighCollisions)
     || !r.ClipRangeToTarget || r.RandomOffsetRadius.HasValue || r.ColliderOverlapTest || r.KeepLengthWhenHitNothing)return;
  enabled.GetValue(__instance,static _=>new Marker());
  r.BeamMediaEffects=null;r.StartMediaEffects=null;r.EndMediaEffects=null;
  if(Interlocked.Increment(ref configured)==1)Log("manipulator configured");
 }

 static bool Hit(BeamEmitter __instance,Vector2 __0,Direction __1,ref BeamEmitter.HitInfo __result){
  if(disabled!=0||!enabled.TryGetValue(__instance,out _))return true;
  try{
   var sim=__instance.Sim!;
   var t=target(__instance,false,false);
   if(__instance.Ship is not {} owner||t==null||!t.ExistsInSim(sim))return true;
   float length=MathF.Min(__instance.GetCurrentRange(),__0.DistanceTo(t.DetWorldCenter));
   var end=__0+Vector2.FromAngle(__1)*length;
   var b=batches.GetValue(sim,static _=>new Batch());
   int tick=sim.Tick;
   lock(b){
    var v=new Stroke(__0,end,tick,owner);
    b.Live[__instance]=v;
   }
   long n=Interlocked.Increment(ref direct);
   if(n==1||n%100000==0)Log($"direct={n} lines={Interlocked.Read(ref lines)}");
   __result=new BeamEmitter.HitInfo{Length=length,EndPoint=end};
   return false;
  }catch(Exception e){disabled=1;Log("Fallback "+e);return true;}
 }
 static void Draw(SimOverlayRenderer __instance,Halfling.Scene2D.DrawEventArgs __1){
  if(drawError!=0)return;
  try{
   var sim=__instance.Sim;
   if(sim==null||sim.Rendering.IsRenderingMiniview||__instance.Game?.Gui.RootWidget.SelfActive!=true||!batches.TryGetValue(sim,out var b))return;
   int tick=sim.Tick;
   long now=Environment.TickCount64;
   if(now-b.Last>=CloudSuite.Bootstrap.Interval){
    b.Last=now;b.View.Clear();
    lock(b){
     foreach(var (em,v) in b.Live){
      if(unchecked((uint)(tick-v.Tick))>1)b.Remove.Add(em);
      else b.View.Add(v);
     }
     foreach(var em in b.Remove)b.Live.Remove(em);
     b.Remove.Clear();
    }
   }
   if(b.View.Count==0)return;
   App.Graphics.SetToMaterial(null);
   int count=0;
   foreach(var v in b.View){
    if(v.Owner.Sim!=sim||!v.Owner.IsWithinSightOfLocalPlayer||v.A==v.B)continue;
    var segment=new Segment(v.A,v.B); if(!__1.ViewRect.IntersectsWith(in segment))continue;
    App.Graphics.Draw<Seg>(new Seg(segment,new Color(.22f,.67f,1f,.55f)));count++;
   }
   if(count>0&&Interlocked.Add(ref lines,count)==count)Log($"first draw={count}");
  }catch(Exception e){drawError=1;Log("Draw stopped "+e);}
 }
}
