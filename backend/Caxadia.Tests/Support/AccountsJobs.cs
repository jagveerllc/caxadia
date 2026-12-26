using Caxadia.Infrastructure;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.Extensions.DependencyInjection;

namespace Caxadia.Tests;

/// <summary>
/// The background work that keeps the app in step with Accounts: charges, deleted people and teams, moderators' decisions.
/// It never ends, so the tests take it out of the app and run one round when they want it.
/// </summary>
public static class AccountsJobs
{
    public static void RemoveAccountsJobs(this IServiceCollection services) =>
        services.Remove(services.Single(s => s.ImplementationType == typeof(AccountsWorker<CaxadiaDbContext>)));

    public static Task RunAccountsJobs(this IServiceProvider services) =>
        ActivatorUtilities.CreateInstance<AccountsWorker<CaxadiaDbContext>>(services).RunAsync(CancellationToken.None);
}
