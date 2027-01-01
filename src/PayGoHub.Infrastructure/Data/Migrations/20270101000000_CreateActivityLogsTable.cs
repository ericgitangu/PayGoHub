using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PayGoHub.Infrastructure.Data.Migrations
{
    /// <summary>
    /// Creates activity_logs as the model maps it. On an empty database nothing else does:
    /// AddActivityLog creates "ActivityLogs", and FixSnakeCaseSchema has no [Migration]
    /// attribute, so EF never runs it. The unused "ActivityLogs" table is left in place.
    /// </summary>
    [DbContext(typeof(PayGoHubDbContext))]
    [Migration("20270101000000_CreateActivityLogsTable")]
    public partial class CreateActivityLogsTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                CREATE TABLE IF NOT EXISTS activity_logs (
                    id uuid NOT NULL,
                    action_type character varying(100) NOT NULL,
                    title character varying(255) NOT NULL,
                    description character varying(2000) NOT NULL,
                    entity_type character varying(100),
                    entity_id uuid,
                    entity_identifier character varying(255),
                    status character varying(50) NOT NULL,
                    performed_by character varying(255),
                    icon character varying(50) NOT NULL,
                    color_class character varying(50) NOT NULL,
                    metadata jsonb,
                    created_at timestamp with time zone NOT NULL,
                    updated_at timestamp with time zone NOT NULL,
                    deleted_at timestamp with time zone,
                    CONSTRAINT ""PK_activity_logs"" PRIMARY KEY (id)
                );
                CREATE INDEX IF NOT EXISTS ""IX_activity_logs_created_at"" ON activity_logs (created_at);
                CREATE INDEX IF NOT EXISTS ""IX_activity_logs_entity_id"" ON activity_logs (entity_id);
                CREATE INDEX IF NOT EXISTS ""IX_activity_logs_entity_identifier"" ON activity_logs (entity_identifier);
                CREATE INDEX IF NOT EXISTS ""IX_activity_logs_entity_type"" ON activity_logs (entity_type);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS activity_logs;");
        }
    }
}
