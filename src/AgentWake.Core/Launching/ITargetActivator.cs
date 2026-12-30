using AgentWake.Core.Configuration;

namespace AgentWake.Core.Launching;

public sealed record LaunchOutcome(bool Success, bool VoiceStarted, string Message);

/// <summary>
/// Launches or focuses a route target and, when supported and requested, starts its voice input.
/// The contract deliberately has no "send" operation: agent-wake never submits a message.
/// </summary>
public interface ITargetActivator
{
    Task<LaunchOutcome> ActivateAsync(RouteConfig route, CancellationToken cancellationToken);
}
