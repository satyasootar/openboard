using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenBoard.Core;


public enum TaskStatus { Backlog, Todo, Doing, Done }

public enum Priority { None, Low, Medium, High, Urgent }

public enum TaskKind { Task, Bug, Feature, Improvement }

public enum ThemeMode { Auto, Light, Dark }

public enum PinKind { Task, Cycle, Module }

public enum LinkKind { Blocks, Relates, Evidence }

public enum ImportMode { Replace, Merge }

/// Where an agent is with a work item. Working and blocked hold it; the core writes `None` as "".
[JsonConverter(typeof(AgentSessionConverter))]
public enum AgentSession { None, Working, Blocked, Idle }

public sealed class AgentSessionConverter : JsonConverter<AgentSession>
{
    public override AgentSession Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetString() switch
        {
            "working" => AgentSession.Working,
            "blocked" => AgentSession.Blocked,
            "idle" => AgentSession.Idle,
            _ => AgentSession.None,
        };

    public override void Write(Utf8JsonWriter writer, AgentSession value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            AgentSession.Working => "working",
            AgentSession.Blocked => "blocked",
            AgentSession.Idle => "idle",
            _ => "",
        });
}

public sealed record Project
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool Archived { get; set; }
    public long SortOrder { get; set; }
    public long CreatedAt { get; set; }
    public string Key { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Color { get; set; } = "";
    public List<string> ThemeColors { get; set; } = new();
    public ThemeMode ThemeMode { get; set; }
    public long ThemeIntensity { get; set; } = 50;
    public long ThemeGrain { get; set; }

    public bool Same(Project? other) => other is not null && Json.Same(this, other);
}

public sealed record Pin
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public PinKind Kind { get; set; }
    public string ItemId { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record ItemLink
{
    public string Id { get; set; } = "";
    public string SourceItem { get; set; } = "";
    public LinkKind Kind { get; set; }
    public string? TargetItem { get; set; }
    public string? TargetRef { get; set; }
    public long CreatedAt { get; set; }
}

public sealed record Cycle
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string StartDate { get; set; } = "";
    public string EndDate { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record Module
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record TaskLabel
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record Lane
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public TaskStatus Status { get; set; }
    public long SortOrder { get; set; }
}

public sealed record TaskItem
{
    public string HowToTest { get; set; } = "";
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string LaneId { get; set; } = "";
    public long Number { get; set; }
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public TaskStatus Status { get; set; }
    public Priority Priority { get; set; }
    public string? DueDate { get; set; }
    /// The day work starts (`YYYY-MM-DD`); the core refuses one after the due date.
    public string? StartDate { get; set; }
    public long SortOrder { get; set; }
    public long CreatedAt { get; set; }
    public long? CompletedAt { get; set; }
    public List<string> LabelIds { get; set; } = new();
    public TaskKind Kind { get; set; }
    public string? CycleId { get; set; }
    public string? ModuleId { get; set; }
    public long? ArchivedAt { get; set; }
    /// The linked commit's full hash and Git's committer timestamp (ISO 8601 with a time zone), as
    /// the store answers them. Read-only here: `ProjectStore.UpdateTask` leaves both out of what
    /// it sends, because the core takes a `commit_id` in an update as an edit of the link.
    public string? CommitId { get; set; }
    public string? CommitDate { get; set; }
    /// The agent that holds the work item or held it last, like "claude". Only the claim and
    /// release calls change it and `AgentSession`; saving a task leaves them alone.
    public string Agent { get; set; } = "";
    // On the property too: the options' JsonStringEnumConverter would win over the enum's attribute.
    [JsonConverter(typeof(AgentSessionConverter))]
    public AgentSession AgentSession { get; set; }
    /// Who made the item and who finished it: the actor names from its History ("claude-code",
    /// "cli", or empty for the app). The core reads them from History; saving never changes them.
    public string CreatedBy { get; set; } = "";
    public string CompletedBy { get; set; } = "";

    public bool Same(TaskItem? other) => other is not null && Json.Same(this, other);
}

public sealed record TaskChange
{
    public string TaskId { get; set; } = "";
    public long At { get; set; }
    public string Field { get; set; } = "";
    public string OldValue { get; set; } = "";
    public string NewValue { get; set; } = "";
    public string Actor { get; set; } = "";
}

/// <summary>
/// Whose agent an actor name is, by the core's table: a provider ("claude", "openai"), "agent" for
/// a name it doesn't know, "you" for the app, "cli" for the command line.
/// </summary>
public sealed record AgentProvider
{
    public string Id { get; set; } = "agent";
    public string Name { get; set; } = "Agent";
}

/// <summary>Home's numbers and lists across every project, as the core's <c>home</c> call returns them.</summary>
public sealed record HomeData
{
    public HomeCounts Counts { get; set; } = new();
    public List<HomeDeadline> Deadlines { get; set; } = new();
    public List<HomeInProgress> InProgress { get; set; } = new();
    public List<HomeRecent> Recent { get; set; } = new();
    public List<TaskItem> Done { get; set; } = new();
    public List<HomeProject> Projects { get; set; } = new();
}

public sealed record HomeCounts
{
    public int Open { get; set; }
    public int InProgress { get; set; }
    public int DueThisWeek { get; set; }
    public int Overdue { get; set; }
    public int DoneThisWeek { get; set; }
}

public enum DeadlineGroup { Overdue, Today, Tomorrow, ThisWeek, NextWeek, Later }

public sealed record HomeDeadline
{
    public DeadlineGroup Group { get; set; }
    public TaskItem Task { get; set; } = new();
}

public sealed record HomeInProgress
{
    public TaskItem Task { get; set; } = new();
    public string Lane { get; set; } = "";
}

public sealed record HomeRecent
{
    public TaskItem Task { get; set; } = new();
    /// <summary>What the item's latest History entry did: "created", "moved to Testing".</summary>
    public string Change { get; set; } = "";
    public long At { get; set; }
    public string Actor { get; set; } = "";
}

public sealed record HomeProject
{
    public string ProjectId { get; set; } = "";
    public int Backlog { get; set; }
    public int Todo { get; set; }
    public int Doing { get; set; }
    public int Done { get; set; }
    public string? NextDue { get; set; }
    public long ChangedAt { get; set; }
    public TaskItem? UpNext { get; set; }
    public int Open => Backlog + Todo + Doing;
}

/// <summary>An image on a work item, kept by the core in the folder beside the store.</summary>
public sealed record Attachment
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string MediaType { get; set; } = "";
}

public sealed record NewProject
{
    public string Name { get; set; } = "";
    public string Key { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Color { get; set; } = "";
    public List<string> ThemeColors { get; set; } = new();
    public ThemeMode ThemeMode { get; set; }
    public long ThemeIntensity { get; set; } = 50;
    public long ThemeGrain { get; set; }
}

public sealed record SearchResults
{
    public List<Project> Projects { get; set; } = new();
    public List<TaskItem> Tasks { get; set; } = new();
    public List<Module> Modules { get; set; } = new();
}

public sealed record ImportSummary
{
    public uint Projects { get; set; }
    public uint Tasks { get; set; }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new CoreException(CoreErrorKind.Storage, "The store answered with nothing.");

    public static bool Same<T>(T a, T b) => Write(a) == Write(b);

    public static T Copy<T>(T value) => Read<T>(Write(value));
}
