using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Api.Workflows;

public sealed record WorkflowNode(string Id, string Type, JsonObject? Config);
public sealed record WorkflowEdge(string From, string To, string? Branch = null);
public sealed record WorkflowDefinition(int SchemaVersion, IReadOnlyList<WorkflowNode> Nodes, IReadOnlyList<WorkflowEdge> Edges);
public sealed record ValidationResult(IReadOnlyList<string> Errors, IReadOnlyList<string> ExecutionOrder)
{
    public bool IsValid => Errors.Count == 0;
}

public static class WorkflowEngine
{
    private static readonly HashSet<string> SupportedNodes = ["trigger.manual", "data.set", "logic.condition", "action.log"];

    public static ValidationResult Validate(WorkflowDefinition definition)
    {
        var errors = new List<string>();
        if (definition.SchemaVersion != 1) errors.Add("schemaVersion must be 1.");
        if (definition.Nodes.Count is < 1 or > 100) errors.Add("A workflow must contain between 1 and 100 nodes.");
        if (!definition.Nodes.Any(x => x.Type == "trigger.manual")) errors.Add("A manual trigger node is required.");
        if (definition.Nodes.Count(x => x.Type == "trigger.manual") > 1) errors.Add("Only one manual trigger is supported in this version.");
        var duplicateIds = definition.Nodes.GroupBy(x => x.Id).Where(x => string.IsNullOrWhiteSpace(x.Key) || x.Count() > 1).Select(x => x.Key);
        foreach (var id in duplicateIds) errors.Add($"Node ID '{id}' is empty or duplicated.");
        var known = definition.Nodes.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var node in definition.Nodes)
        {
            if (!SupportedNodes.Contains(node.Type)) errors.Add($"Node '{node.Id}' has unsupported type '{node.Type}'.");
            if (node.Type == "data.set" && (node.Config?["key"] is not JsonValue || node.Config["value"] is null)) errors.Add($"Node '{node.Id}' requires config.key and config.value.");
            if (node.Type == "logic.condition" && (node.Config?["key"] is null || node.Config["equals"] is null)) errors.Add($"Node '{node.Id}' requires config.key and config.equals.");
        }
        foreach (var edge in definition.Edges)
        {
            if (!known.Contains(edge.From) || !known.Contains(edge.To)) errors.Add($"Connection '{edge.From}' → '{edge.To}' references a missing node.");
            if (edge.From == edge.To) errors.Add($"Node '{edge.From}' cannot connect to itself.");
            if (edge.Branch is not null and not ("true" or "false")) errors.Add($"Connection '{edge.From}' → '{edge.To}' has an unsupported branch label.");
            if (definition.Nodes.Any(x => x.Id == edge.From && x.Type != "logic.condition") && edge.Branch is not null) errors.Add($"Only condition nodes may use branch labels.");
        }
        foreach (var condition in definition.Nodes.Where(x => x.Type == "logic.condition"))
        {
            var branches = definition.Edges.Where(x => x.From == condition.Id).Select(x => x.Branch).ToArray();
            if (branches.Any(x => x is null) || branches.Count(x => x == "true") > 1 || branches.Count(x => x == "false") > 1)
                errors.Add($"Condition node '{condition.Id}' must have at most one true and one false branch, each explicitly labelled.");
        }
        if (errors.Count > 0) return new ValidationResult(errors, []);
        var outgoing = definition.Edges.GroupBy(x => x.From).ToDictionary(x => x.Key, x => x.Select(e => e.To).ToArray());
        var indegree = definition.Nodes.ToDictionary(x => x.Id, _ => 0);
        foreach (var edge in definition.Edges) indegree[edge.To]++;
        var queue = new Queue<string>(indegree.Where(x => x.Value == 0).Select(x => x.Key));
        var order = new List<string>();
        while (queue.TryDequeue(out var id))
        {
            order.Add(id);
            if (outgoing.TryGetValue(id, out var next)) foreach (var target in next) if (--indegree[target] == 0) queue.Enqueue(target);
        }
        if (order.Count != definition.Nodes.Count) errors.Add("Workflow connections must not contain cycles.");
        if (definition.Nodes.SingleOrDefault(x => x.Type == "trigger.manual") is { } trigger && order.FirstOrDefault() != trigger.Id) errors.Add("The manual trigger must be the first node in the graph.");
        return new ValidationResult(errors, order);
    }

    public static (JsonObject Output, IReadOnlyList<object> Steps) Execute(WorkflowDefinition definition, JsonObject input, CancellationToken cancellationToken = default, string? resumeAfterNodeId = null, string? resumeBranch = null, Action<JsonObject, object>? onStepCompleted = null)
    {
        var validation = Validate(definition);
        if (!validation.IsValid) throw new InvalidOperationException(string.Join(" ", validation.Errors));
        var values = (JsonObject)input.DeepClone();
        var nodes = definition.Nodes.ToDictionary(x => x.Id);
        var steps = new List<object>();
        string? current;
        if (resumeAfterNodeId is null) current = definition.Nodes.Single(x => x.Type == "trigger.manual").Id;
        else
        {
            var previous = nodes.TryGetValue(resumeAfterNodeId, out var completedNode) ? completedNode : throw new InvalidOperationException("Checkpoint references an unknown node.");
            current = definition.Edges.FirstOrDefault(x => x.From == resumeAfterNodeId && (previous.Type != "logic.condition" || x.Branch == resumeBranch))?.To;
        }
        var visited = 0;
        while (current is not null && visited++ <= definition.Nodes.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = nodes[current];
            if (node.Type == "data.set") values[(string)node.Config!["key"]!] = node.Config["value"]?.DeepClone();
            if (node.Type == "logic.condition")
            {
                var key = (string)node.Config!["key"]!;
                var passed = JsonNode.DeepEquals(values[key], node.Config["equals"]);
                var conditionStep = new { nodeId = node.Id, nodeType = node.Type, status = "Completed", branch = passed ? "true" : "false" };
                steps.Add(conditionStep);
                onStepCompleted?.Invoke((JsonObject)values.DeepClone(), conditionStep);
                var branch = passed ? "true" : "false";
                current = definition.Edges.FirstOrDefault(x => x.From == node.Id && x.Branch == branch)?.To;
                continue;
            }
            var completedStep = new { nodeId = node.Id, nodeType = node.Type, status = "Completed" };
            steps.Add(completedStep);
            onStepCompleted?.Invoke((JsonObject)values.DeepClone(), completedStep);
            current = definition.Edges.FirstOrDefault(x => x.From == node.Id)?.To;
        }
        return (values, steps);
    }

    public static WorkflowDefinition Parse(string json) => JsonSerializer.Deserialize<WorkflowDefinition>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new JsonException("Workflow definition is empty.");
}
