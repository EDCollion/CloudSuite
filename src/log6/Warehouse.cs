using System.Runtime.CompilerServices;
using Cosmoteer.Data;
using Cosmoteer.Resources;
using Cosmoteer.Ships.Crew.Pathing;
using Cosmoteer.Ships.Parts.Resources;
using Cosmoteer.Ships.Resources;
using Sink=Cosmoteer.Ships.Resources.ResourceManager.SinkInfo;
using Source=Cosmoteer.Ships.Resources.ResourceManager.SourceInfo;
namespace CloudLogistics;
public static partial class Entry
{
    // Built before the original parallel sweep. A minimum can disprove a match,
    // but never selects a supplier. Real deliveries always go through vanilla.
    sealed class Supply {
        internal readonly Dictionary<ID<ResourceRules>,int> Lowest=new();
        internal int Tick,Version;
        internal bool Ready; internal volatile bool Needed;
        internal void Scan(ResourceManager owner,List<Source> sources,int tick,int version){
            Ready=false;
            if(!Needed)return;
            Lowest.Clear();
            int min=int.MaxValue;
            foreach(var meta in sources){
                if(!ReferenceEquals(meta.Owner,owner))continue;
                var s=meta.Source;
                if(!s.IsValidResourceSource||s.ResourceTypeRules?.IsStackable!=true)continue;
                var id=s.ResourceType;
                int rank=s.SortPriority;
                if(!Lowest.TryGetValue(id,out int prev)||rank<prev)Lowest[id]=rank;
                min=Math.Min(min,rank);
            }
            Lowest[ResourceRules.Stackable]=min;
            Version=version;Tick=tick;Ready=true;
        }
    }
    readonly record struct Family(Snapshot Demand,ID<ResourceRules>? Preferred,ID<ResourceRules>? Stock,
        int Amount,ContiguousPathSet Path,int Region,bool Absent);
    static readonly ConditionalWeakTable<FlexResourceGrid,Ledger> ledgers=new();
    internal static double Delay(int misses,bool untyped,bool absent) =>
        !absent ? .25 : !untyped ? .5 : misses switch { <=1=>.5,2=>1,3=>2,4=>4,_=>8 };
    internal static bool Eligible(int request,int arriving,int list,bool priority,bool reserved,bool bound)=>
        request==0&&arriving==0&&list==0&&!priority&&!reserved&&!bound;
    sealed class Ledger {
        readonly Dictionary<Family,(double Time,int Misses,Sink Who)> records=new();
        public bool Lookup(Family key,Sink who,double now,bool generic,out bool shared,out bool deep){
            shared=deep=false;
            lock(records){
                if(!records.TryGetValue(key,out var r))return false;
                double wait=Delay(r.Misses,generic,key.Absent);
                if(!Recent(now,r.Time,wait))return false;
                shared=!ReferenceEquals(who,r.Who);
                deep=now-r.Time>=.5;
                return true;
            }
        }
        public void Complete(Family key,Sink who,double now,bool miss){
            lock(records){
                if(!miss){records.Remove(key);return;}
                if(records.Count>=64&&!records.ContainsKey(key))records.Clear();
                bool prior=records.TryGetValue(key,out var last)&&last.Time<=now;
                if(prior&&last.Time==now)return;
                records[key]=(now,prior?Math.Min(5,last.Misses+1):1,who);
            }
        }
    }
    static bool FastEmpty(bool fresh,bool stock,bool preferred,int amount,int lowest,int rank) =>
        fresh&&!stock&&!preferred&&amount==0&&lowest>=rank;
    static bool Warehouse(Sink info,Cache c,FlexResourceGrid.ResourceTile tile,Generation gen,
        Snapshot state,double now,int tick,bool firstOrChanged){
        var s=info.Sink;
        var supply=gen.Supply;
        supply.Needed=true;
        if(!Eligible(state.Req,state.EnRoute,info.Sources.Count,info.HighPriority,
            info.AutoJobs.Any()||Manual(info).Count!=0,tile.Grid.GetSupplierTargets().Any()))return false;
        if(state.Kind==ResourceRules.Stackable && state.Want==ResourceRules.Stackable &&
           supply.Lowest.TryGetValue(ResourceRules.Stackable,out int minimum) &&
           FastEmpty(supply.Ready&&supply.Tick==tick&&supply.Version==gen.Value,tile.ResourceType.HasValue,
                     tile.PreferredResourceType.Confirmed.HasValue,tile.Resources,minimum,state.Rank)){
            info.SourceType=state.Want;c.Result=state.Want;c.Valid=false;c.Count=0;c.Failures=0;c.Key=default;
            Interlocked.Increment(ref c.M.Direct);
            return true;
        }
        var sets=s.Part?.ContiguousPathSets;
        if(sets==null)return false;
        ContiguousPathSet? set=null;
        for(int i=0;i<sets.Count;i++){
            var (path,rect)=sets[i];
            if(!rect.Contains(tile.ShipCell))continue;
            if(set!=null&&!ReferenceEquals(set,path))return false;
            set=path;
        }
        if(set==null)return false;
        bool generic=state.Want==ResourceRules.Stackable;
        bool absent=supply.Ready&&supply.Tick==tick&&supply.Version==gen.Value&&
            (!supply.Lowest.TryGetValue(state.Want,out int rank)||rank>=state.Rank);
        // No compatible source in this ship's fresh index: unrelated supply changes
        // cannot create a match. Otherwise keep the original version and short TTL.
        var key=new Family(absent?state with {Sources=0}:state,tile.PreferredResourceType.Confirmed,
            tile.ResourceType,tile.Resources,set,set.ContiguityNumber,absent);
        var ledger=ledgers.GetValue(tile.Grid,static _=>new());
        firstOrChanged|=c.Key!=key;
        c.Pending=ledger;c.Key=key;
        if(firstOrChanged||!ledger.Lookup(key,info,now,generic,out bool shared,out bool deep))return false;
        if(shared)Interlocked.Increment(ref c.M.Shared);
        if(deep)Interlocked.Increment(ref c.M.Deep);
        if(absent)Interlocked.Increment(ref c.M.Absent);
        return true;
    }
}
