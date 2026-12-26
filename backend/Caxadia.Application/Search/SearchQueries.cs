using Caxadia.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Search;

/// <summary>
/// Search. Callers still filter what these match through <c>ContentAccess</c>; these only narrow the rows.
/// <list type="bullet">
/// <item>Posts: PostgreSQL full-text search over the title and body (the generated <c>"SearchVector"</c> column and its GIN
/// index, created by the migration outside the EF model). It has each word as written (the <c>simple</c> configuration) and
/// its stem (<c>english</c>), so a post matches when it has the words of the query or other forms of them ("leaking",
/// "leaked"), in any letter case. The query takes web-search syntax (<c>"a phrase"</c>, <c>or</c>, <c>-word</c>) and its
/// last term as written matches as a prefix, so a half-typed word finds the rest of it.</item>
/// <item>Profiles: the handle or display name contains the text (as before), through pg_trgm indexes.</item>
/// </list>
/// </summary>
public static class SearchQueries
{
    /// <summary>The ids of posts whose title or body matches <paramref name="query"/>, readable or not.</summary>
    public static IQueryable<Guid> MatchingPosts(ICaxadiaDbContext db, string query) =>
        // websearch_to_tsquery parses the query; the last lexeme of its text form ('word') becomes a prefix ('word':*).
        db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM "Posts"
            WHERE "SearchVector" @@ (regexp_replace(websearch_to_tsquery('simple', {query})::text, '''$', ''':*')::tsquery ||
                websearch_to_tsquery('english', {query}))
            """);

    /// <summary>A LIKE pattern for text that contains <paramref name="text"/> anywhere, with LIKE's wildcards escaped (by \).</summary>
    public static string Containing(string text) => "%" + StartingWith(text);

    /// <summary>A LIKE pattern for text that starts with <paramref name="text"/>.</summary>
    public static string StartingWith(string text) => text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
}
