using System.Text.Encodings.Web;
using Caxadia.Application.Agents;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Caxadia.Api.Auth;

/// <summary>A team agent's credential (<c>cax_</c>). The agent is a member of its own, so no person stands behind it.</summary>
public sealed class AgentHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, InstanceConfiguration instance, AgentAuthentication agents)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Agent";

    // 402 when the team's plan has no agents, and 503 when the team can't be checked.
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (BearerChallenge.TokenOf(Request) is not { } token) return AuthenticateResult.NoResult();
        if (!instance.Enabled("apiKeys") || await agents.Authenticate(token, Context.RequestAborted) is not { } actor)
            return AuthenticateResult.Fail("The credential is unknown, revoked or expired.");
        Context.Features.Set(actor);
        return AuthenticateResult.Success(new AuthenticationTicket(Agents.ForKey(SchemeName, null, actor.CredentialId!.Value.ToString(), actor.Scopes), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        BearerChallenge.Write(Context);
        return Task.CompletedTask;
    }
}
