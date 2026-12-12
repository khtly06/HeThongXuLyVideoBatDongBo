using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaApi.Migrations
{
    /// <inheritdoc />
    public partial class AddDatabaseConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_videos_dimensions",
                table: "videos",
                sql: "(width IS NULL OR width > 0) AND (height IS NULL OR height > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_videos_duration",
                table: "videos",
                sql: "duration IS NULL OR duration >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_videos_file_size",
                table: "videos",
                sql: "file_size >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_outbox_published_at",
                table: "outbox_messages",
                sql: "status <> 'Published' OR published_at IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_outbox_retry_count",
                table: "outbox_messages",
                sql: "retry_count >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_outbox_status",
                table: "outbox_messages",
                sql: "status IN ('Pending', 'Published', 'Failed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_max_attempts",
                table: "jobs",
                sql: "max_attempts > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_status",
                table: "jobs",
                sql: "status IN ('Pending', 'Processing', 'Completed', 'Failed', 'Retry', 'Cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_task_type",
                table: "jobs",
                sql: "task_type IN ('Thumbnail', 'Metadata', 'Transcode')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_videos_dimensions",
                table: "videos");

            migrationBuilder.DropCheckConstraint(
                name: "ck_videos_duration",
                table: "videos");

            migrationBuilder.DropCheckConstraint(
                name: "ck_videos_file_size",
                table: "videos");

            migrationBuilder.DropCheckConstraint(
                name: "ck_outbox_published_at",
                table: "outbox_messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_outbox_retry_count",
                table: "outbox_messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_outbox_status",
                table: "outbox_messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_jobs_max_attempts",
                table: "jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_jobs_status",
                table: "jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_jobs_task_type",
                table: "jobs");
        }
    }
}
