using System.Text.Json.Nodes;
using Refit;
using Sample.Client.Models;

// The body Refit sends for a client built with default RefitSettings, once with every optional
// member left unset and once with each set to the value its type defaults to. The second is what
// tells "not sent" apart from "never written": a client that drops 0 and false is as wrong as one
// that sends them for a member nobody set.
var serializer = new SystemTextJsonContentSerializer();

var unset = await Wire(new NewTicket { Title = "Printer jam", Channel = Channel.Phone });
var chosen = await Wire(
    new NewTicket
    {
        Title = "Printer jam",
        Channel = Channel.Phone,
        DueAt = default(DateTimeOffset),
        Priority = 0,
        Urgent = false,
        Kind = Channel.Email,
        Note = "",
    }
);

Console.WriteLine($"unset:  {unset.ToJsonString()}");
Console.WriteLine($"chosen: {chosen.ToJsonString()}");

string[] optional = ["dueAt", "priority", "urgent", "kind", "note"];
var failures = new List<string>();

foreach (var name in new[] { "DueAt", "Priority" })
{
    if (Nullable.GetUnderlyingType(typeof(NewTicket).GetProperty(name)!.PropertyType) is null)
    {
        failures.Add($"{name} is not nullable");
    }
}

failures.AddRange(optional.Where(unset.ContainsKey).Select(name => $"{name} was sent unset"));
failures.AddRange(
    optional.Where(name => !chosen.ContainsKey(name)).Select(name => $"{name} was dropped when set")
);

if (!unset.ContainsKey("title") || !unset.ContainsKey("channel"))
{
    failures.Add("a required member was not sent");
}

foreach (var failure in failures)
{
    Console.WriteLine($"FAILED: {failure}");
}

return failures.Count == 0 ? 0 : 1;

async Task<JsonObject> Wire(NewTicket ticket) =>
    JsonNode.Parse(await serializer.ToHttpContent(ticket).ReadAsStringAsync())!.AsObject();
