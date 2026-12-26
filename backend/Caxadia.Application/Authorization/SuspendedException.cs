namespace Caxadia.Application.Authorization;

/// <summary>403 <c>suspended</c>: a moderator hid the person's profile. They read and export, and appeal in the account center.</summary>
public sealed class SuspendedException : ProblemException
{
    public SuspendedException() : base("suspended", 403, "Your profile is hidden",
        "A moderator hid your profile. You can still read and export your data. Your account center has the decision and how to appeal it.") =>
        LinkKeys = [AccountPages.Account];
}
