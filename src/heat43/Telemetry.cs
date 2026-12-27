using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using Cosmoteer.Ships.Networks;
using Cosmoteer.Ships.Networks.Queries;
namespace CloudHeat;
internal static class Telemetry
{
    static readonly ConditionalWeakTable<object,Window> windows=new();
    static readonly ConcurrentDictionary<int,Window> pending=new();
    static int sequence,fault,writing;
    static Timer? timer;
    internal static void Start()=>timer=new Timer(Flush,null,15000,15000);
    internal static double Percent(long x,long cap)=>cap>0?100d*x/cap:0;
    internal sealed class Window
    {
        internal readonly int Id=Interlocked.Increment(ref sequence);
        internal string Label="";
        internal int Count,N,Before,After,Max,Limited,Zero,Peak;
        internal long Total,Capacity,LastCap;
        internal double Load,Fill;
        internal void Add(int n,int before,int after,int max,long cap,int delivered){
            Count++;N=n;Before=before;After=after;Max=max;LastCap=cap;
            Total+=delivered;Capacity+=cap;Peak=Math.Max(Peak,delivered);
            Load=Math.Max(Load,Percent(delivered,cap));
            Fill=Math.Max(Fill,Percent(before,max));
            if(cap==0)Zero++;
            if(after>0 && delivered==cap)Limited++;
        }
        internal string Line()=>FormattableString.Invariant($"net={Id} {Label} samples={Count} radiators_last={N} cap_last_s={LastCap/500d:F1} cooling_avg_s={Total/500d/Count:F1} cooling_peak_s={Peak/500d:F1} load_pct={Percent(Total,Capacity):F2} peak_pct={Load:F2} before={Before/1000d:F3} after={After/1000d:F3} buffer_max={Max/1000d:F3} peak_fill_pct={Fill:F2} limited={Limited} zero_cap={Zero}");
        internal void Reset(){Count=Limited=Zero=Peak=0;Total=Capacity=0;Load=Fill=0;}
    }
    internal static void Record(ISubnetworkResourceSourceQueryResult q,PartNetworkResourceOutput o,int n,int before,long cap,int removed){
        if(fault!=0)return;
        try{
            if(o.Ship is not {} ship||!ship.IsLocalPlayerShip)return;
            var w=windows.GetValue(q,static _=>new());
            lock(w){
                if(w.Count==0){
                    w.Label=$"ship={ship.UniqueID} name=[{ship.Metadata.PlainShipName}]";
                    pending[w.Id]=w;
                }
                w.Add(n,before,q.AvailableResources,q.MaxResources,cap,removed);
            }
        }catch(Exception e){if(Interlocked.Exchange(ref fault,1)==0)Entry.Log("Telemetry disabled "+e);}
    }
    static void Flush(object? unused){
        if(Interlocked.Exchange(ref writing,1)!=0)return;
        try{
            var b=new System.Text.StringBuilder();
            foreach(var kv in pending){
                var w=kv.Value;
                lock(w){
                    pending.TryRemove(w.Id,out _);
                    if(w.Count>0){b.AppendLine(w.Line());w.Reset();}
                }
            }
            if(b.Length>0)Entry.Log("Cooling window 15s\n"+b);
        }catch(Exception e){Entry.Log("Report error "+e.Message);}
        finally{Volatile.Write(ref writing,0);}
    }
}
