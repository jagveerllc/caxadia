using Microsoft.Extensions.Options;

namespace Caxadia.Application.Instance;

/// <summary>Who may read this instance's social content (<c>Instance:Visibility</c>).</summary>
public enum InstanceVisibility
{
    /// <summary>Sign-in for everything: anonymous requests get 401 on every <c>/api</c> route except <c>/api/config</c>.</summary>
    Private,

    /// <summary>Anonymous reads of published, instance-visible content. Team-only content still needs membership.</summary>
    Public
}

/// <summary>The <c>Instance</c> configuration section (Caxadia).</summary>
public sealed class InstanceOptions
{
    public const string SectionName = "Instance";

    public InstanceVisibility Visibility { get; set; } = InstanceVisibility.Private;

    /// <summary>Anything but an explicit <c>public</c> is private, so a bad value never opens the instance.</summary>
    public bool IsPrivate => Visibility != InstanceVisibility.Public;
}

/// <summary>Fails startup on an <c>Instance:Visibility</c> that is neither <c>private</c> nor <c>public</c>.</summary>
public sealed class InstanceOptionsValidator : IValidateOptions<InstanceOptions>
{
    public ValidateOptionsResult Validate(string? name, InstanceOptions options) => Enum.IsDefined(options.Visibility)
        ? ValidateOptionsResult.Success
        : ValidateOptionsResult.Fail("Instance:Visibility must be private or public.");
}
