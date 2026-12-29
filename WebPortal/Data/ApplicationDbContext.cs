// Copyright 2026 ZiYueCommentary
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CbmrWebAdmin.WebPortal.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    public const string CreateAuditLogsSql = """
        CREATE TABLE IF NOT EXISTS "audit_logs" (
            "id" INTEGER NOT NULL CONSTRAINT "PK_audit_logs" PRIMARY KEY AUTOINCREMENT,
            "timestamp_utc" TEXT NOT NULL,
            "user_name" TEXT NOT NULL,
            "action" TEXT NOT NULL,
            "target" TEXT NULL,
            "details" TEXT NULL,
            "ip_address" TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_audit_logs_timestamp_utc" ON "audit_logs" ("timestamp_utc");
        CREATE INDEX IF NOT EXISTS "IX_audit_logs_action_timestamp_utc" ON "audit_logs" ("action", "timestamp_utc");
        CREATE INDEX IF NOT EXISTS "IX_audit_logs_user_name" ON "audit_logs" ("user_name");
        """;

    public const string HasAuditLogsIpAddressSql =
        """SELECT COUNT(*) AS "Value" FROM pragma_table_info('audit_logs') WHERE "name" = 'ip_address'""";

    public const string AddAuditLogsIpAddressSql = """ALTER TABLE "audit_logs" ADD COLUMN "ip_address" TEXT NULL""";

    internal const string CreatePortalSessionsSql = """
        CREATE TABLE IF NOT EXISTS "portal_sessions" (
            "Id" TEXT NOT NULL PRIMARY KEY,
            "UserId" TEXT NOT NULL REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE,
            "ExpiresUtc" TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_portal_sessions_UserId" ON "portal_sessions" ("UserId");
        CREATE INDEX IF NOT EXISTS "IX_portal_sessions_ExpiresUtc" ON "portal_sessions" ("ExpiresUtc");
        """;

    public const string CreatePlayerSteamNotesSql = """
        CREATE TABLE IF NOT EXISTS "player_steam_notes" (
            "id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "player_name" TEXT NOT NULL,
            "note" TEXT NOT NULL,
            "created_by" TEXT NOT NULL,
            "created_at_utc" TEXT NOT NULL,
            "updated_by" TEXT NOT NULL,
            "updated_at_utc" TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS "known_steam_accounts" (
            "note_id" INTEGER NOT NULL REFERENCES "player_steam_notes" ("id") ON DELETE CASCADE,
            "steam_id" TEXT NOT NULL COLLATE NOCASE,
            "remark" TEXT NOT NULL,
            PRIMARY KEY ("note_id", "steam_id")
        );
        CREATE INDEX IF NOT EXISTS "IX_player_steam_notes_updated_at_utc" ON "player_steam_notes" ("updated_at_utc");
        CREATE INDEX IF NOT EXISTS "IX_known_steam_accounts_steam_id" ON "known_steam_accounts" ("steam_id");
        """;

    public const string CreatePlayerBehaviorEntriesSql = """
        CREATE TABLE IF NOT EXISTS "player_behavior_entries" (
            "id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "player_name" TEXT NOT NULL,
            "steam_id" TEXT NULL,
            "description" TEXT NOT NULL,
            "occurred_at_utc" TEXT NOT NULL,
            "created_by" TEXT NOT NULL,
            "created_at_utc" TEXT NOT NULL,
            "updated_by" TEXT NOT NULL,
            "updated_at_utc" TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_player_behavior_entries_occurred_at_utc" ON "player_behavior_entries" ("occurred_at_utc");
        """;

    public DbSet<AuditLogEntry> AuditLogs => Set<AuditLogEntry>();
    public DbSet<PlayerSteamNote> PlayerSteamNotes => Set<PlayerSteamNote>();
    public DbSet<PlayerBehaviorEntry> PlayerBehaviorEntries => Set<PlayerBehaviorEntry>();
    internal DbSet<PortalSession> PortalSessions => Set<PortalSession>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<PortalSession>(entity =>
        {
            entity.ToTable("portal_sessions");
            entity.HasKey(session => session.Id);
            entity.HasOne(session => session.User).WithMany().HasForeignKey(session => session.UserId);
            entity.HasIndex(session => session.ExpiresUtc);
        });

        builder.Entity<AuditLogEntry>(entity =>
        {
            entity.ToTable("audit_logs");
            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.Id).HasColumnName("id");
            entity.Property(entry => entry.TimestampUtc).HasColumnName("timestamp_utc").IsRequired();
            entity.Property(entry => entry.UserName).HasColumnName("user_name").IsRequired();
            entity.Property(entry => entry.Action).HasColumnName("action").IsRequired();
            entity.Property(entry => entry.Target).HasColumnName("target");
            entity.Property(entry => entry.Details).HasColumnName("details");
            entity.Property(entry => entry.IpAddress).HasColumnName("ip_address");
            entity.HasIndex(entry => entry.TimestampUtc);
            entity.HasIndex(entry => new { entry.Action, entry.TimestampUtc });
            entity.HasIndex(entry => entry.UserName);
        });

        builder.Entity<PlayerSteamNote>(entity =>
        {
            entity.ToTable("player_steam_notes");
            entity.Property(note => note.Id).HasColumnName("id");
            entity.Property(note => note.PlayerName).HasColumnName("player_name");
            entity.Property(note => note.Note).HasColumnName("note");
            entity.Property(note => note.CreatedBy).HasColumnName("created_by");
            entity.Property(note => note.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(note => note.UpdatedBy).HasColumnName("updated_by");
            entity.Property(note => note.UpdatedAtUtc).HasColumnName("updated_at_utc").IsConcurrencyToken();
            entity.HasIndex(note => note.UpdatedAtUtc);
            entity.HasMany(note => note.Accounts).WithOne().HasForeignKey(account => account.NoteId);
        });

        builder.Entity<KnownSteamAccount>(entity =>
        {
            entity.ToTable("known_steam_accounts");
            entity.HasKey(account => new { account.NoteId, account.SteamId });
            entity.Property(account => account.NoteId).HasColumnName("note_id");
            entity.Property(account => account.SteamId).HasColumnName("steam_id").UseCollation("NOCASE");
            entity.Property(account => account.Remark).HasColumnName("remark");
            entity.HasIndex(account => account.SteamId);
        });

        builder.Entity<PlayerBehaviorEntry>(entity =>
        {
            entity.ToTable("player_behavior_entries");
            entity.Property(entry => entry.Id).HasColumnName("id");
            entity.Property(entry => entry.PlayerName).HasColumnName("player_name");
            entity.Property(entry => entry.SteamId).HasColumnName("steam_id");
            entity.Property(entry => entry.Description).HasColumnName("description");
            entity.Property(entry => entry.OccurredAtUtc).HasColumnName("occurred_at_utc");
            entity.HasIndex(entry => entry.OccurredAtUtc);
            entity.Property(entry => entry.CreatedBy).HasColumnName("created_by");
            entity.Property(entry => entry.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(entry => entry.UpdatedBy).HasColumnName("updated_by");
            entity.Property(entry => entry.UpdatedAtUtc).HasColumnName("updated_at_utc").IsConcurrencyToken();
        });
    }
}