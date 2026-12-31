using System.Text.Json;
namespace Reserve;

// Adapter for controlled experiments. No prompt or thread dispatch capability.
// Both identities are opaque SHA-256 digests supplied by the host.
public static class ResumeBridge
{
    public record Request(ResumeSample First, ResumeSample? Last, Handoff? Evidence, int WeekFloor, int Five=15);
    public static int Run(string action,string folder,string json)
    {
        try
        {
            var store=new ResumeStore(folder);
            var input=JsonSerializer.Deserialize<Request>(json) ?? throw new InvalidDataException();
            var now=DateTimeOffset.UtcNow;
            if(action=="arm")
            {
                var ticket=ResumeTicket.Arm(input.First,new Settings(true,input.Five,input.WeekFloor),true,now);
                if(ticket==null) return 2;
                store.Save(ticket);
                Console.WriteLine("Armed");
                return 0;
            }
            if(action=="claim" && input.Last!=null && input.Evidence!=null)
            {
                var decision=store.Claim(input.Evidence,input.First,input.Last,now);
                Console.WriteLine(decision);
                return decision==ResumeDecision.Claimed?0:3;
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidDataException or NullReferenceException)
        {
            Console.WriteLine("Unavailable");
        }
        return 2;
    }
}
