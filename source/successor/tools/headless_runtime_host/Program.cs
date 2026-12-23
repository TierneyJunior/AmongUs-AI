using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Impostor.Hazel.Udp;

namespace EHR.HeadlessRuntime;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new() { MaxDepth=8 };
    private const int MaxFrame=65535; // One terminal newline keeps the total frame <=64 KiB.
    private static int nativeFactoryCalls;
    internal static int NativeFactoryCalls => Volatile.Read(ref nativeFactoryCalls);
    private static async Task<int> Main(string[] args)
    {
        // Unknown modes are rejected before source/controller construction or factory allocation.
        if(args.Length!=1 || args[0] is not ("--synthetic-replay-only" or "--self-test" or "--experimental-independent-lan")) return 2;
        if(args[0]=="--experimental-independent-lan") return await IndependentRuntimeHost.RunAsync();
        ClientDatagramTransport.Factory=()=>
        { Interlocked.Increment(ref nativeFactoryCalls); throw new InvalidOperationException("Live factory forbidden."); };
        if(args[0]=="--self-test") return await SelfTests.Run();
        var output=Channel.CreateBounded<byte[]>(64);
        var broken=new CancellationTokenSource();
        var actors=new Dictionary<string,ParticipantActor>();
        string instance=Guid.NewGuid().ToString("D");
        bool started=false, allDrained=false, protocolValid=true;
        var actorStops=new Dictionary<string,Task>();
        int lastRequest=0;
        void Emit(string type,int request,Dictionary<string,object?> fields)
        {
            fields.Add("version",1); fields.Add("type",type);fields.Add("request_id",request);
            var data=JsonSerializer.SerializeToUtf8Bytes(fields,Json);
            if(data.Length>MaxFrame || !output.Writer.TryWrite(data))
            { broken.Cancel(); }
        }
        var writer=Task.Run(async()=>
        {
            try
            {
                var stdout=Console.OpenStandardOutput();
                await foreach(var bytes in output.Reader.ReadAllAsync())
                { await stdout.WriteAsync(bytes); await stdout.WriteAsync(new byte[]{10}); await stdout.FlushAsync(); }
            }
            catch(Exception) {broken.Cancel();throw;}
        });
        try
        {
            await foreach(var bytes in Frames(Console.OpenStandardInput(),broken.Token))
            {
                using var document=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=8});
                var root=document.RootElement;
                Unique(root);
                if(root.ValueKind!=JsonValueKind.Object || Int(root,"version")!=1) throw new FormatException();
                string type=Text(root,"type"); int request=Int(root,"request_id");
                if(request<=lastRequest || request<=0) throw new FormatException();
                lastRequest=request;
                if(type=="start")
                {
                    Exact(root,"version","type","request_id","run_id","slots","scenario");
                    if(started)throw new FormatException();
                    string run=Uuid(root,"run_id");
                    var slots=root.GetProperty("slots");
                    if(slots.ValueKind!=JsonValueKind.Array || slots.GetArrayLength()!=2
                        || slots[0].GetString()!="alpha" || slots[1].GetString()!="beta") throw new FormatException();
                    string scenario=Text(root,"scenario");
                    if(scenario is not ("valid" or "malformed" or "start-only"))throw new FormatException();
                    started=true;
                    Emit("ready",request,new(){{"sidecar_instance_id",instance}});
                    actors.Add("alpha",new(run,instance,"alpha",7,7,scenario,Emit));
                    actors.Add("beta",new(run,instance,"beta",8,8,scenario,Emit));
                    continue;
                }
                if(!started)throw new FormatException();
                if(type=="stop")
                {
                    Exact(root,"version","type","request_id");
                    allDrained=(await Task.WhenAll(actors.Values.Select(a=>a.StopAsync()))).All(x=>x);
                    Emit("stopped",request,new(){{"drained",allDrained}}); break;
                }
                if(type=="replay_advance")
                {
                    Exact(root,"version","type","request_id","milliseconds");
                    int delta=Int(root,"milliseconds"); if(delta<0 || delta>60000)throw new FormatException();
                    foreach(var actor in actors.Values)actor.Advance(delta); continue;
                }
                string slot=Text(root,"slot");
                if(!actors.TryGetValue(slot,out var selected))throw new FormatException();
                switch(type)
                {
                    case "snapshot":
                        Exact(root,"version","type","request_id","slot");selected.Snapshot(request);break;
                    case "replay_round":
                        Exact(root,"version","type","request_id","slot");selected.ReplayRound();break;
                    case "stop_actor":
                        Exact(root,"version","type","request_id","slot");
                        if(actorStops.ContainsKey(slot))throw new FormatException();
                        async Task ReportStop()
                        { bool drained=await selected.StopAsync(); Emit("actor_stopped",request,new(){{"slot",slot},{"drained",drained}}); }
                        actorStops.Add(slot,ReportStop());break;
                    case "propose_wait":
                        Exact(root,"version","type","request_id","slot","context","observation_ref","choice");
                        var context=ReadContext(root.GetProperty("context"));
                        if(context.slot!=slot)throw new FormatException();
                        var reference=Uuid(root,"observation_ref");var choice=Text(root,"choice");
                        if(choice!="wait")throw new FormatException();
                        Emit("result",request,new(){{"slot",slot},{"status",selected.Propose(context,reference,choice)},
                            {"context",context},{"observation_ref",reference}});break;
                    case "forbidden_action":
                        Exact(root,"version","type","request_id","slot","action");
                        if(Text(root,"action") is not ("move" or "task" or "vote"))throw new FormatException();
                        Emit("result",request,new(){{"slot",slot},{"status","refused"},{"context",null},{"observation_ref",null}});break;
                    default: throw new FormatException();
                }
            }
        }
        catch(Exception)
        {
            protocolValid=false;
            try {Emit("error",0,new(){{"code","protocol-error"}});}catch(Exception){}
        }
        finally
        {
            // EOF/crash never leaves an actor running. Do not replace or report drain before actual source completion.
            if(!allDrained) allDrained=(await Task.WhenAll(actors.Values.Select(a=>a.StopAsync()))).All(x=>x);
            await Task.WhenAll(actorStops.Values);
            output.Writer.TryComplete();
            try {await writer;}catch(Exception){allDrained=false;}
            broken.Dispose();
        }
        return protocolValid && allDrained && NativeFactoryCalls==0?0:1;
    }
    private static ProposalContext ReadContext(JsonElement value)
    {
        Exact(value,"run_id","slot","sidecar_instance_id","controller_instance_id","transport_epoch","session_epoch",
            "round_sequence","subject_generation","ship_generation","observation_revision","policy_revision");
        string slot=Text(value,"slot");if(slot is not ("alpha" or "beta"))throw new FormatException();
        long Positive(string name){var p=value.GetProperty(name);if(!p.TryGetInt64(out long n)||n<(name=="subject_generation"?0:1))throw new FormatException();return n;}
        if(Int(value,"policy_revision")!=1)throw new FormatException();
        return new(Uuid(value,"run_id"),slot,Uuid(value,"sidecar_instance_id"),Uuid(value,"controller_instance_id"),
            Positive("transport_epoch"),Positive("session_epoch"),Positive("round_sequence"),Positive("subject_generation"),
            Positive("ship_generation"),Positive("observation_revision"),1);
    }
    private static void Unique(JsonElement value)
    {
        if(value.ValueKind==JsonValueKind.Object)
        {
            var seen=new HashSet<string>();foreach(var property in value.EnumerateObject())
            {if(!seen.Add(property.Name))throw new FormatException();Unique(property.Value);}
        }
        else if(value.ValueKind==JsonValueKind.Array)foreach(var item in value.EnumerateArray())Unique(item);
    }
    private static void Exact(JsonElement value,params string[] fields)
    { if(value.ValueKind!=JsonValueKind.Object || !value.EnumerateObject().Select(p=>p.Name).ToHashSet().SetEquals(fields))throw new FormatException(); }
    private static int Int(JsonElement value,string key)
    { var p=value.GetProperty(key);return p.TryGetInt32(out int n)?n:throw new FormatException(); }
    private static string Text(JsonElement value,string key)
    { var p=value.GetProperty(key);return p.ValueKind==JsonValueKind.String?p.GetString()!:throw new FormatException(); }
    private static string Uuid(JsonElement value,string key)
    { string text=Text(value,key);return Guid.TryParseExact(text,"D",out var guid) && guid.ToString("D")==text?text:throw new FormatException(); }
    private static async IAsyncEnumerable<byte[]> Frames(Stream input,[System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken token)
    {
        byte[] chunk=new byte[4096];using var current=new MemoryStream();
        while(true)
        {
            int count=await input.ReadAsync(chunk,token);
            if(count==0){if(current.Length!=0)throw new FormatException();yield break;}
            for(int i=0;i<count;i++)
            {
                if(chunk[i]==10)
                {
                    if(current.Length==0)throw new FormatException();
                    yield return current.ToArray();current.SetLength(0);
                }
                else
                {if(current.Length>=MaxFrame)throw new FormatException();current.WriteByte(chunk[i]);}
            }
        }
    }
}
