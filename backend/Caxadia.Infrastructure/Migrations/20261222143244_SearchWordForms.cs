using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Caxadia.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SearchWordForms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Each word as written ('simple') and its stem ('english'): SearchQueries.MatchingPosts asks for either.
            migrationBuilder.Sql("""
                ALTER TABLE "Posts" DROP COLUMN "SearchVector";
                ALTER TABLE "Posts" ADD COLUMN "SearchVector" tsvector
                    GENERATED ALWAYS AS (to_tsvector('simple'::regconfig, coalesce("Title", '') || ' ' || "Body") ||
                        to_tsvector('english'::regconfig, coalesce("Title", '') || ' ' || "Body")) STORED;
                CREATE INDEX "IX_Posts_SearchVector" ON "Posts" USING gin ("SearchVector");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "Posts" DROP COLUMN "SearchVector";
                ALTER TABLE "Posts" ADD COLUMN "SearchVector" tsvector
                    GENERATED ALWAYS AS (to_tsvector('simple'::regconfig, coalesce("Title", '') || ' ' || "Body")) STORED;
                CREATE INDEX "IX_Posts_SearchVector" ON "Posts" USING gin ("SearchVector");
                """);
        }
    }
}
