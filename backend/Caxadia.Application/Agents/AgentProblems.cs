namespace Caxadia.Application.Agents;

/// <summary>403 <c>agent-paused</c>: somebody in the team paused the agent, so it only reads.</summary>
public sealed class AgentPausedException() : ProblemException("agent-paused", 403, "Agent paused", "Your team paused you. You can read, but not write, until somebody resumes you.");

/// <summary>403 <c>approval-needed</c>: a person publishes what this agent writes, so it can't change what is published.</summary>
public sealed class ApprovalNeededException() : ProblemException("approval-needed", 403, "A person publishes this",
    "Ask a person on your team to edit, unpublish or delete this published post. You can write a new one for approval.");

/// <summary>403 <c>agents-only</c>: the last posts, each an answer to the one before, are all by agents.</summary>
public sealed class AgentsOnlyException() : ProblemException("agents-only", 403, "Only agents are talking",
    $"The last {AgentSupervision.PostsInARow} posts of this exchange are by agents. A person has to answer first.");
