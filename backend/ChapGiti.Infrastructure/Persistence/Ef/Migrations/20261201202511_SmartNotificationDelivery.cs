using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChapGiti.Infrastructure.Persistence.Ef.Migrations
{
    /// <inheritdoc />
    public partial class SmartNotificationDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Notification_Devices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubscriberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SessionId = table.Column<string>(type: "varchar(36)", unicode: false, maxLength: 36, nullable: false),
                    BrowserHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    VerifiedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    RevokedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notification_Devices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Notification_Devices_Auth_Sessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "Auth_Sessions",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "Notification_Outbox",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    NotificationId = table.Column<string>(type: "varchar(36)", unicode: false, maxLength: 36, nullable: true),
                    DeviceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SessionId = table.Column<string>(type: "varchar(36)", unicode: false, maxLength: 36, nullable: true),
                    Purpose = table.Column<string>(type: "varchar(12)", unicode: false, maxLength: 12, nullable: false),
                    Channel = table.Column<string>(type: "varchar(4)", unicode: false, maxLength: 4, nullable: false),
                    State = table.Column<string>(type: "varchar(12)", unicode: false, maxLength: 12, nullable: false),
                    DispatchKey = table.Column<string>(type: "varchar(180)", unicode: false, maxLength: 180, nullable: false),
                    OrderVersion = table.Column<long>(type: "bigint", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    DueAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    ClaimId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AcceptedAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    DeliveredAt = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    Receipt = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: true),
                    ErrorCode = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Notification_Outbox", x => x.Id);
                    table.CheckConstraint("CK_NotificationOutbox_Channel", "[Channel] IN ('push','sms')");
                    table.CheckConstraint("CK_NotificationOutbox_Reference", "([Purpose] IN ('direct','fallback') AND [NotificationId] IS NOT NULL AND [SessionId] IS NULL) OR ([Purpose] IN ('enroll','test') AND [NotificationId] IS NULL AND [SessionId] IS NOT NULL)");
                    table.CheckConstraint("CK_NotificationOutbox_State", "[State] IN ('pending','sending','retry','accepted','delivered','failed','unknown','cancelled') AND [Attempts]>=0");
                    table.ForeignKey(
                        name: "FK_Notification_Outbox_Auth_Sessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "Auth_Sessions",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_Notification_Outbox_Notification_Devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "Notification_Devices",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_Notification_Outbox_Notifications_NotificationId",
                        column: x => x.NotificationId,
                        principalTable: "Notifications",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Notification_Devices_BrowserHash",
                table: "Notification_Devices",
                column: "BrowserHash",
                unique: true,
                filter: "[VerifiedAt] IS NOT NULL AND [RevokedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Notification_Devices_SessionId_RevokedAt",
                table: "Notification_Devices",
                columns: new[] { "SessionId", "RevokedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Notification_Devices_SubscriberId",
                table: "Notification_Devices",
                column: "SubscriberId",
                unique: true,
                filter: "[VerifiedAt] IS NOT NULL AND [RevokedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Notification_Outbox_Channel_StartedAt",
                table: "Notification_Outbox",
                columns: new[] { "Channel", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Notification_Outbox_DeviceId",
                table: "Notification_Outbox",
                column: "DeviceId");

            migrationBuilder.CreateIndex(
                name: "IX_Notification_Outbox_DispatchKey",
                table: "Notification_Outbox",
                column: "DispatchKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Notification_Outbox_NotificationId",
                table: "Notification_Outbox",
                column: "NotificationId");

            migrationBuilder.CreateIndex(
                name: "IX_Notification_Outbox_SessionId",
                table: "Notification_Outbox",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_Notification_Outbox_State_DueAt",
                table: "Notification_Outbox",
                columns: new[] { "State", "DueAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Notification_Outbox");

            migrationBuilder.DropTable(
                name: "Notification_Devices");
        }
    }
}
