using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ResumeBlocks;

// What the tools take and return. A resume read with get_resume can be sent back to save_resume as it is.
public record LineData(string? Id = null, string? Text = null);
public record EntryData(string? ItemId = null, Kind? Kind = null, string? Title = null, string? Organization = null,
    string? Location = null, string? Dates = null, string? Tags = null, List<LineData>? Lines = null);
public record SectionData(Kind Kind, string? Title = null, List<EntryData>? Entries = null);
public record ResumeData(string? ResumeId = null, string? CopyOf = null, string? Name = null, string? Template = null,
    int? Pages = null, List<SectionData>? Sections = null);

/// <summary>The answer to a tool call. Json is the whole library when the call changed it, and Message says how.</summary>
public record Reply(JsonObject Result, string? Json = null, string? Message = null);

/// <summary>A problem the model can read and put right.</summary>
public class ToolException(string message) : Exception(message);

/// <summary>
/// Lets Claude read the library and save resumes, as an MCP server on standard input and output (--mcp).
/// If the app is open it does the work itself, so changes appear at once and can be undone. If not, the library file is changed.
/// </summary>
public static class Mcp
{
    static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    static readonly UTF8Encoding Utf8 = new(false);

    const string Instructions = """
        Resume Blocks is where the user keeps their resumes. Each resume is built from a shared library of items (jobs, projects, schools, skill groups) and their lines.
        When you tailor a resume for a company, save it here with save_resume, named after the company and role, instead of only writing it in the chat. Read the library first and reuse its items and lines. Never add a fact the user didn't give.
        """;

    const string Tools = """
        [
          {
            "name": "list_resumes",
            "description": "List the saved resumes: id, name, template and page count.",
            "inputSchema": { "type": "object", "properties": {} },
            "annotations": { "readOnlyHint": true }
          },
          {
            "name": "get_resume",
            "description": "Read one resume as it prints, with the ids save_resume needs. The user's contact details are printed on every resume but are not included here.",
            "inputSchema": { "type": "object", "properties": { "resume_id": { "type": "string" } }, "required": ["resume_id"] },
            "annotations": { "readOnlyHint": true }
          },
          {
            "name": "get_library",
            "description": "Read every item in the library with all of its lines, including those no resume uses.",
            "inputSchema": { "type": "object", "properties": {} },
            "annotations": { "readOnlyHint": true }
          },
          {
            "name": "save_resume",
            "description": "Create a resume, or change one if resume_id is given. To tailor an existing resume for a company, pass copy_of so the original stays as it is. Anything left out stays the same, but sections, when given, replaces all of the resume's sections, so include the ones to keep. Returns the page count; to shorten a resume, leave out lines.",
            "inputSchema": {
              "type": "object",
              "properties": {
                "resume_id": { "type": "string", "description": "The resume to change. Leave out to create one." },
                "copy_of": { "type": "string", "description": "Create the new resume as a copy of the one with this id." },
                "name": { "type": "string", "description": "Such as 'Acme - Backend Engineer'. Not printed. Required for a new resume." },
                "template": { "type": "string", "enum": ["Jake's Resume", "Sourabh Bajaj", "FAANGPath", "EngineeringResumes"] },
                "sections": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "kind": { "type": "string", "enum": ["Summary", "Experience", "Project", "Education", "Skills", "Other"] },
                      "title": { "type": "string", "description": "The printed heading. Leave out for the usual one." },
                      "entries": {
                        "type": "array",
                        "items": {
                          "type": "object",
                          "description": "A library item, by item_id. Without item_id, a new item is added to the library from the other fields.",
                          "properties": {
                            "item_id": { "type": "string" },
                            "title": { "type": "string", "description": "Job title, project name, degree, or skill group. For a Summary, a name only the user sees." },
                            "organization": { "type": "string", "description": "Employer or school. For a Project, its tools." },
                            "location": { "type": "string" },
                            "dates": { "type": "string" },
                            "tags": { "type": "string", "description": "Search words, comma-separated. Not printed." },
                            "lines": {
                              "type": "array",
                              "description": "The lines to print, in order: bullets, single skills, or summary paragraphs. The item's other lines are switched off on this resume. **Double asterisks** print bold.",
                              "items": {
                                "type": "object",
                                "description": "id alone prints the library's wording. id with text rewords the line on this resume only. text alone adds a new line to the library.",
                                "properties": { "id": { "type": "string" }, "text": { "type": "string" } }
                              }
                            }
                          }
                        }
                      }
                    },
                    "required": ["kind"]
                  }
                }
              }
            },
            "annotations": { "readOnlyHint": false, "destructiveHint": true }
          }
        ]
        """;

    // ---------- protocol ----------

    /// <summary>Answers requests, one per line, until the client closes the input.</summary>
    public static async Task Serve(string dir, string key)
    {
        using var input = new StreamReader(Console.OpenStandardInput(), Utf8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true, NewLine = "\n" };
        while (await input.ReadLineAsync() is { } line)
        {
            if (line.Length == 0) continue;
            JsonObject? request = null;
            try { request = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { }
            var answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request?["id"]?.DeepClone() };
            if (request == null) answer["error"] = Problem(-32700, "Not a JSON-RPC request");
            else if (request["id"] == null) continue; // a notification
            else
            {
                var p = request["params"] as JsonObject;
                var method = request["method"]?.ToString();
                switch (method)
                {
                    case "initialize":
                        var asked = p?["protocolVersion"]?.ToString();
                        answer["result"] = new JsonObject
                        {
                            ["protocolVersion"] = Versions.Contains(asked) ? asked : Versions[0],
                            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                            ["serverInfo"] = new JsonObject { ["name"] = "resume-blocks", ["version"] = typeof(Mcp).Assembly.GetName().Version!.ToString(3) },
                            ["instructions"] = Instructions
                        };
                        break;
                    case "ping": answer["result"] = new JsonObject(); break;
                    case "tools/list": answer["result"] = new JsonObject { ["tools"] = JsonNode.Parse(Tools) }; break;
                    case "tools/call": answer["result"] = await Send(dir, key, (p ?? []).ToJsonString()); break;
                    default: answer["error"] = Problem(-32601, "Unknown method: " + method); break;
                }
            }
            await output.WriteLineAsync(answer.ToJsonString());
        }
    }
    static JsonObject Problem(int code, string message) => new() { ["code"] = code, ["message"] = message };

    static JsonObject Text(string text) => new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) };
    static JsonObject Text(object data) => Text(JsonSerializer.Serialize(data, Json));
    public static JsonObject Error(string text) { var r = Text(text); r["isError"] = true; return r; }

    // ---------- reaching the library ----------

    static async Task<JsonNode> Send(string dir, string key, string call)
    {
        try
        {
            using var turn = new Mutex(false, key);
            for (int tries = 0; tries < 20; tries++) // the app may be just opening or closing
            {
                using var pipe = new NamedPipeClientStream(".", key, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                bool open = true;
                try { await pipe.ConnectAsync(100); } catch (TimeoutException) { open = false; }
                if (open)
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await pipe.WriteAsync(Utf8.GetBytes(call + "\n"), limit.Token);
                    var answer = await new StreamReader(pipe, Utf8).ReadLineAsync(limit.Token);
                    return answer != null ? JsonNode.Parse(answer)! : Error("Resume Blocks closed before it answered. Check with list_resumes whether the change was saved.");
                }
                if (!App.Enter(turn, 100)) continue;
                try
                {
                    var store = new Store(dir);
                    var reply = Call(store.Read(), call);
                    if (reply.Json != null) store.Save(reply.Json);
                    return reply.Result;
                }
                finally { turn.ReleaseMutex(); }
            }
            return Error("Resume Blocks is open but not answering. If it was updated recently, close it and open it again.");
        }
        catch (OperationCanceledException) { return Error("Resume Blocks took too long to answer. Check with list_resumes whether the change was saved."); }
        catch (Exception e) when (e is JsonException or ArgumentException or NullReferenceException) { return Error("The library file couldn't be read. Open Resume Blocks to see what's wrong."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error("The library can't be used right now: " + e.Message); }
    }

    /// <summary>Runs in the open app: answers calls passed on by --mcp processes.</summary>
    public static async Task Listen(string key, Func<string, JsonObject> answer)
    {
        while (true)
            try
            {
                using var pipe = new NamedPipeServerStream(key, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var reader = new StreamReader(pipe, Utf8);
                if (await reader.ReadLineAsync(limit.Token) is not { } call) continue;
                await pipe.WriteAsync(Utf8.GetBytes(answer(call).ToJsonString() + "\n"), limit.Token);
                await reader.ReadLineAsync(limit.Token); // closing before the other side has read the answer could lose it
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(1000); }
    }

    // ---------- tools ----------

    /// <summary>Runs one tool on a copy of the library, so a call that fails changes nothing.</summary>
    public static Reply Call(string library, string call)
    {
        var db = Store.FromJson(library);
        try
        {
            var p = JsonNode.Parse(call)!;
            var args = (p["arguments"] ?? new JsonObject()).Deserialize<ResumeData>(Json) ?? new();
            switch (p["name"]?.ToString())
            {
                case "list_resumes": return new(Text(db.Resumes.Select(r => Describe(db, r)).ToList()));
                case "get_resume": return new(Text(Describe(db, Find(db, args.ResumeId)) with { Sections = Sections(Find(db, args.ResumeId)) }));
                case "get_library": return new(Text(db.Items.Select(i => Describe(i) with
                {
                    Kind = i.Kind,
                    Tags = Some(i.Tags),
                    Lines = i.Lines.Select(l => new LineData(l.Id, l.Text)).ToList()
                }).ToList()));
                case "save_resume":
                    var saved = Save(db, args);
                    return new(Text(Describe(db, saved)), Store.ToJson(db), $"Claude saved {saved.Name}");
                default: return new(Error("There is no tool with that name."));
            }
        }
        catch (ToolException e) { return new(Error(e.Message)); }
        catch (Exception e) when (e is JsonException or NullReferenceException) { return new(Error("The arguments aren't in the right form. " + e.Message)); }
    }

    static string? Some(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
    static Resume Find(Db db, string? id) => db.Resumes.FirstOrDefault(r => r.Id == id)
        ?? throw new ToolException($"There is no resume with id \"{id}\". list_resumes gives the ids.");
    static ResumeData Describe(Db db, Resume r) => new(r.Id, null, r.Name, Template.Get(r.Template).Name, LayoutEngine.Build(db.Contact, r).Count);
    static EntryData Describe(Item i) => new(i.Id, null, Some(i.Title), Some(i.Org), Some(i.Place), Some(i.Dates));
    static List<SectionData> Sections(Resume r) => r.Sections.Select(s => new SectionData(s.Kind, s.Title, s.Entries.Select(e => Describe(e.Item) with
    {
        Lines = e.Lines.Where(l => l.On && Some(l.Text) != null).Select(l => new LineData(l.LineId, l.Text)).ToList()
    }).ToList())).ToList();

    static Resume Save(Db db, ResumeData a)
    {
        if (a.ResumeId != null && a.CopyOf != null) throw new ToolException("Give resume_id to change a resume or copy_of to make a new one, not both.");
        var name = a.Name?.Trim();
        if (name == "" || name == null && a.ResumeId == null) throw new ToolException("Give the resume a name, such as the company and role.");
        // Checked before anything is made, so a missing id is reported as such.
        var from = (a.ResumeId ?? a.CopyOf) is { } id ? Find(db, id) : null;
        var r = from == null ? Resume.Blank(name!) : a.CopyOf != null ? db.Copy(from, name!) : from;
        if (from == null) db.Resumes.Add(r);
        if (name != null) r.Name = name;

        if (a.Template != null && a.Template != r.Template)
        {
            var t = Template.All.FirstOrDefault(t => t.Name == a.Template)
                ?? throw new ToolException("The templates are " + string.Join(", ", Template.All.Select(t => t.Name)) + ".");
            (r.Template, r.Size, r.Margin) = (t.Name, t.Size, t.Margin);
        }
        if (a.Sections != null)
        {
            var before = r.Sections.SelectMany(s => s.Entries).ToLookup(e => e.ItemId);
            var used = new HashSet<string>();
            r.Sections = new(a.Sections.Select(s => new Section
            {
                Kind = s.Kind,
                Title = s.Title ?? Kinds.Heading(s.Kind),
                Entries = new((s.Entries ?? []).Select(e =>
                {
                    var item = ItemFor(db, e, s.Kind);
                    if (!used.Add(item.Id)) throw new ToolException($"{item.Display} ({item.Id}) is on the resume twice.");
                    var entry = before[item.Id].FirstOrDefault() ?? Entry.From(item);
                    if (e.Lines != null) SetLines(entry, e.Lines);
                    return entry;
                }).ToList())
            }).ToList());
        }
        db.Link(); // other resumes get new lines switched off
        return r;
    }

    static Item ItemFor(Db db, EntryData e, Kind kind)
    {
        if (e.ItemId != null)
        {
            var item = db.Items.FirstOrDefault(i => i.Id == e.ItemId)
                ?? throw new ToolException($"There is no library item with id \"{e.ItemId}\". get_library gives the ids.");
            if (new[] { (e.Title, item.Title), (e.Organization, item.Org), (e.Location, item.Place), (e.Dates, item.Dates), (e.Tags, item.Tags) }
                .Any(x => x.Item1 != null && x.Item1 != x.Item2))
                throw new ToolException($"{item.Display} ({item.Id}) is shared by every resume, so its title, organization, location, dates and tags can't be changed here. "
                    + "Leave them out, or ask the user to change them in the app. Lines can be reworded for one resume.");
            return item;
        }
        var made = new Item
        {
            Kind = e.Kind ?? kind, Title = e.Title?.Trim() ?? "", Org = e.Organization?.Trim() ?? "",
            Place = e.Location?.Trim() ?? "", Dates = e.Dates?.Trim() ?? "", Tags = e.Tags?.Trim() ?? ""
        };
        if (made.Title.Length + made.Org.Length == 0) throw new ToolException("Each entry needs an item_id, or a title for a new library item.");
        static string Key(Item i) => $"{i.Kind}\n{i.Title}\n{i.Org}\n{i.Dates}".ToLowerInvariant();
        if (db.Items.FirstOrDefault(i => Key(i) == Key(made)) is { } same)
            throw new ToolException($"{same.Display} is already in the library. Use item_id \"{same.Id}\".");
        db.Items.Add(made);
        return made;
    }

    static void SetLines(Entry entry, List<LineData> lines)
    {
        foreach (var l in entry.Lines) l.On = false;
        int at = 0;
        foreach (var l in lines)
        {
            var text = l.Text?.Trim();
            if (text == "" || text == null && l.Id == null) throw new ToolException($"A line of {entry.Item.Display} has no text.");
            var line = entry.Lines.FirstOrDefault(r => l.Id != null ? r.LineId == l.Id : r.Line!.Text == text);
            if (line == null)
            {
                if (l.Id != null) throw new ToolException($"{entry.Item.Display} has no line with id \"{l.Id}\". get_library gives the ids.");
                var added = new Line { Text = text! };
                entry.Item.Lines.Add(added);
                entry.Lines.Add(line = new LineRef { LineId = added.Id, Line = added, On = false });
            }
            if (line.On) throw new ToolException($"{entry.Item.Display} has the same line twice: {line.Text}");
            line.On = true;
            line.Text = text ?? line.Line!.Text;
            entry.Lines.Move(entry.Lines.IndexOf(line), at++);
        }
    }
}
