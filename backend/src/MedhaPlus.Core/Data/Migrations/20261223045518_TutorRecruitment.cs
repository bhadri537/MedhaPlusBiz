using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MedhaPlus.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class TutorRecruitment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Channel",
                table: "Templates",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "WhatsApp");

            migrationBuilder.AddColumn<string>(
                name: "Subject",
                table: "Templates",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "OptOuts",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "phone");

            migrationBuilder.CreateTable(
                name: "RecruitmentAudit",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Actor = table.Column<string>(type: "text", nullable: false),
                    Action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContactName = table.Column<string>(type: "text", nullable: true),
                    RunId = table.Column<Guid>(type: "uuid", nullable: true),
                    Details = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecruitmentAudit", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RecruitmentContacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Email = table.Column<string>(type: "text", nullable: true),
                    EmailHash = table.Column<string>(type: "text", nullable: true),
                    CountryCode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Mobile = table.Column<string>(type: "text", nullable: true),
                    PhoneHash = table.Column<string>(type: "text", nullable: true),
                    City = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    EmailStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    WhatsAppStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    EmailIssue = table.Column<string>(type: "text", nullable: true),
                    PhoneIssue = table.Column<string>(type: "text", nullable: true),
                    LastEmailSentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastWhatsAppSentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConsentGiven = table.Column<bool>(type: "boolean", nullable: false),
                    ConsentSource = table.Column<string>(type: "text", nullable: true),
                    ConsentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    OptedOutAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecruitmentContacts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RecruitmentRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EmailSubject = table.Column<string>(type: "text", nullable: true),
                    EmailBody = table.Column<string>(type: "text", nullable: true),
                    WhatsAppBody = table.Column<string>(type: "text", nullable: true),
                    BatchSize = table.Column<int>(type: "integer", nullable: false),
                    BatchDelayMinutes = table.Column<int>(type: "integer", nullable: false),
                    LastOpenedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastOpenedBatch = table.Column<int>(type: "integer", nullable: true),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CancelledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecruitmentRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RecruitmentSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    BatchSize = table.Column<int>(type: "integer", nullable: false),
                    BatchDelayMinutes = table.Column<int>(type: "integer", nullable: false),
                    DailyMessageLimit = table.Column<int>(type: "integer", nullable: false),
                    DuplicateWindowDays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecruitmentSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RecruitmentMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContactName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Channel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Recipient = table.Column<string>(type: "text", nullable: false),
                    RecipientHash = table.Column<string>(type: "text", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: true),
                    Body = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true),
                    BatchNumber = table.Column<int>(type: "integer", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    QueuedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LockedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LinkOpenedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FailedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ProviderMessageId = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecruitmentMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecruitmentMessages_RecruitmentContacts_ContactId",
                        column: x => x.ContactId,
                        principalTable: "RecruitmentContacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_RecruitmentMessages_RecruitmentRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "RecruitmentRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "RecruitmentSettings",
                columns: new[] { "Id", "BatchDelayMinutes", "BatchSize", "DailyMessageLimit", "DuplicateWindowDays" },
                values: new object[] { 1, 5, 10, 100, 7 });

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentAudit_At",
                table: "RecruitmentAudit",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentAudit_ContactId",
                table: "RecruitmentAudit",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentContacts_EmailHash",
                table: "RecruitmentContacts",
                column: "EmailHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentContacts_Name",
                table: "RecruitmentContacts",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentContacts_PhoneHash",
                table: "RecruitmentContacts",
                column: "PhoneHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentMessages_Channel_Status_NextAttemptAt",
                table: "RecruitmentMessages",
                columns: new[] { "Channel", "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentMessages_ContactId",
                table: "RecruitmentMessages",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentMessages_CreatedAt",
                table: "RecruitmentMessages",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentMessages_ProviderMessageId",
                table: "RecruitmentMessages",
                column: "ProviderMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentMessages_RecipientHash",
                table: "RecruitmentMessages",
                column: "RecipientHash");

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentMessages_RunId",
                table: "RecruitmentMessages",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentRuns_CreatedAt",
                table: "RecruitmentRuns",
                column: "CreatedAt");

            // Starter texts, inserted once. They can be edited or deleted on the Templates page.
            migrationBuilder.Sql("""
                INSERT INTO "Templates" ("Id", "Name", "Channel", "Subject", "Category", "Language", "ProviderTemplateParams", "CreatedAt", "UpdatedAt", "Body") VALUES
                ('6f0d2a52-0c1e-4b7e-9a55-5d2f3c1a0001', 'Tutor recruitment email', 'Email', '{FirstName|Hello}, teach online with MedhaPlus', 'Tutor recruitment', 'en', '{}', now(), now(),
                'Hi {FirstName|there},

                MedhaPlus is an online tuition platform with live classes for Classes 1 to 12, and we are looking for tutors in {City|South India}.

                As a MedhaPlus tutor you can:
                - Set your own fees, schedule and availability
                - Teach live with webcam, whiteboard and polls
                - Reach more students and show your qualifications and experience

                Apply here: https://medhaplus.in/apply-tutor

                Regards,
                Team MedhaPlus'),
                ('6f0d2a52-0c1e-4b7e-9a55-5d2f3c1a0002', 'Tutor recruitment WhatsApp', 'WhatsApp', NULL, 'Tutor recruitment', 'en', '{}', now(), now(),
                'Hi {FirstName|there}, this is MedhaPlus. We are looking for tutors in {City|South India} for live online classes (Classes 1 to 12). You set your own fees and schedule.

                Apply here: https://medhaplus.in/apply-tutor

                Reply STOP if you do not want these messages.')
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Without the Channel column, email texts would be offered for WhatsApp.
            migrationBuilder.Sql("""DELETE FROM "Templates" WHERE "Channel" = 'Email';""");
            migrationBuilder.Sql("""DELETE FROM "OptOuts" WHERE "Kind" = 'email';""");

            migrationBuilder.DropTable(
                name: "RecruitmentAudit");

            migrationBuilder.DropTable(
                name: "RecruitmentMessages");

            migrationBuilder.DropTable(
                name: "RecruitmentSettings");

            migrationBuilder.DropTable(
                name: "RecruitmentContacts");

            migrationBuilder.DropTable(
                name: "RecruitmentRuns");

            migrationBuilder.DropColumn(
                name: "Channel",
                table: "Templates");

            migrationBuilder.DropColumn(
                name: "Subject",
                table: "Templates");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "OptOuts");
        }
    }
}
