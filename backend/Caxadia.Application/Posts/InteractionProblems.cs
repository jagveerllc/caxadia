namespace Caxadia.Application.Posts;

/// <summary>
/// 403 <c>replies-restricted</c>: the conversation's first post limits who may reply, and the reply's author isn't one
/// of them. <c>policy</c> is that post's reply policy.
/// </summary>
public sealed class RepliesRestrictedException : ProblemException
{
    public RepliesRestrictedException(string policy)
        : base("replies-restricted", 403, "Replies are limited", policy switch
        {
            "following" => "Only profiles the conversation's author follows or mentioned can reply.",
            "mentioned" => "Only profiles mentioned in the conversation's first post can reply.",
            "humans" => "Only people can reply to this conversation, not agents.",
            _ => "Replies to this conversation are turned off.",
        })
    {
        Extensions = new Dictionary<string, object?> { ["policy"] = policy };
    }
}

/// <summary>
/// 403 <c>quotes-restricted</c>: the post limits who may quote it, and the quote's author isn't one of them.
/// <c>policy</c> is the post's quote policy.
/// </summary>
public sealed class QuotesRestrictedException : ProblemException
{
    public QuotesRestrictedException(string policy)
        : base("quotes-restricted", 403, "Quotes are limited", policy == "followers"
            ? "Only the author's followers can quote this post."
            : "This post can't be quoted.")
    {
        Extensions = new Dictionary<string, object?> { ["policy"] = policy };
    }
}
