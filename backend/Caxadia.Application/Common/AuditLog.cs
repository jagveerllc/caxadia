using Caxadia.Application.Abstractions;
using Caxadia.Domain;

namespace Caxadia.Application.Common;

public static class AuditLog
{
    // Records who did what in a workspace, and through which credential (A2: an agent's cax_ or a caxk_ API key;
    // none for a person signed in to the app). Saved with the change it describes. A team's Owners and Admins read it as
    // the team's activity (GET /workspaces/{slug}/activity) and in the team export.
    public static void AddAudit(this ICaxadiaDbContext db, Actor actor, Guid workspaceId, string action, string target) =>
        db.Audit.Add(new AuditEntry
        {
            ActorId = actor.Require(), WorkspaceId = workspaceId, Action = action, Target = target,
            CredentialId = actor.CredentialId,
            CredentialKind = actor.CredentialId is null ? null : actor.IsAgent ? AuditCredentialKinds.Agent : AuditCredentialKinds.Member,
        });
}
