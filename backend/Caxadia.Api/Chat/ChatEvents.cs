using System.Threading.Channels;
using Caxadia.Application.Chat;
using Jagveer.Platform.Runtime;

namespace Caxadia.Api.Chat;

/// <summary>An answer for a page that shows what Chat is doing: <c>step</c> for each read once it ends, then <c>answer</c>.</summary>
internal static class ChatEvents
{
    public static bool AreWanted(HttpRequest request) => request.Headers.Accept.Contains("text/event-stream");

    // Not stopped when the person leaves: ChatService knows what is paid for already and still runs to its end.
    public static async IAsyncEnumerable<StreamEvent> Of(Func<Func<ChatToolTrace, Task>, Task<ChatResponse>> respond)
    {
        var steps = Channel.CreateUnbounded<ChatToolTrace>();
        var response = Respond();
        try
        {
            await foreach (var step in steps.Reader.ReadAllAsync()) yield return new("step", step);
        }
        finally { await response; }
        yield return new("answer", await response);

        async Task<ChatResponse> Respond()
        {
            try { return await respond(step => steps.Writer.WriteAsync(step).AsTask()); }
            finally { steps.Writer.Complete(); }
        }
    }
}
