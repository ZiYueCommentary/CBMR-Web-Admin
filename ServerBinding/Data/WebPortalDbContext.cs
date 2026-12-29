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

using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json;
using CbmrWebAdmin.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CbmrWebAdmin.ServerBinding.Data;

public class WebPortalDbContext(DbContextOptions<WebPortalDbContext> options) : DbContext(options)
{
    private static readonly ConcurrentDictionary<string, DbContextOptions<WebPortalDbContext>> OptionsCache =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public DbSet<Ban> Bans => Set<Ban>();
    public DbSet<Report> Reports => Set<Report>();
    public DbSet<PlayerWarning> Warnings => Set<PlayerWarning>();
    public DbSet<Announcement> Announcements => Set<Announcement>();
    public DbSet<AnnouncementRead> AnnouncementReads => Set<AnnouncementRead>();

    public DbSet<Mute> Mutes => Set<Mute>();

    internal DbSet<MuteAttempt> MuteAttempts => Set<MuteAttempt>();

    internal DbSet<PlayerSessionEntry> PlayerSessions => Set<PlayerSessionEntry>();
    internal DbSet<GameVote> GameVotes => Set<GameVote>();
    internal DbSet<GameBallot> GameBallots => Set<GameBallot>();
    internal DbSet<GameVoteSettingsRow> GameVoteSettings => Set<GameVoteSettingsRow>();

    public void Initialize()
    {
        Database.EnsureCreated();
        Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
        using IDbContextTransaction transaction = Database.BeginTransaction();
        Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "announcements" (
                "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Title" TEXT NOT NULL, "Content" TEXT NOT NULL,
                "ExpiresAtUtc" TEXT NOT NULL, "CreatedAtUtc" TEXT NOT NULL,
                "UpdatedAtUtc" TEXT NOT NULL, "CreatedBy" TEXT NOT NULL, "Revision" INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_announcements_ExpiresAtUtc_CreatedAtUtc_Id"
                ON "announcements" ("ExpiresAtUtc", "CreatedAtUtc", "Id");
            CREATE TABLE IF NOT EXISTS "announcement_reads" (
                "SteamId" TEXT NOT NULL, "AnnouncementId" INTEGER NOT NULL, "Revision" INTEGER NOT NULL,
                "PlayerName" TEXT NULL, "ReadAtUtc" TEXT NULL,
                PRIMARY KEY ("SteamId", "AnnouncementId")
            );
            CREATE TABLE IF NOT EXISTS "Reports" (
                "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "ReporterSteamId" TEXT NOT NULL, "ReporterName" TEXT NOT NULL,
                "ReportedSteamId" TEXT NOT NULL, "ReportedName" TEXT NOT NULL,
                "Content" TEXT NOT NULL, "CreatedAtUtc" TEXT NOT NULL,
                "Handled" INTEGER NOT NULL, "HandledAtUtc" TEXT NULL,
                "Reply" TEXT NULL, "RepliedBy" TEXT NULL, "ReplyDeliveredAtUtc" TEXT NULL,
                "Accepted" INTEGER NULL, "ReplyIsReview" INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS "Warnings" (
                "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "SteamId" TEXT NOT NULL, "Reason" TEXT NOT NULL, "IssuedBy" TEXT NOT NULL,
                "IssuedAtUtc" TEXT NOT NULL, "DeliveredAtUtc" TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_Warnings_SteamId_DeliveredAtUtc" ON "Warnings" ("SteamId", "DeliveredAtUtc");
            CREATE TABLE IF NOT EXISTS "mutes" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_mutes" PRIMARY KEY AUTOINCREMENT,
                "steamid" TEXT NOT NULL,
                "kind" INTEGER NOT NULL,
                "reason" TEXT NOT NULL,
                "duration" INTEGER NULL,
                "started_at" TEXT NOT NULL,
                "expires_at" INTEGER NULL,
                "revoked_at" INTEGER NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_mutes_steamid_kind" ON "mutes" ("steamid", "kind");
            CREATE TABLE IF NOT EXISTS "mute_attempts" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_mute_attempts" PRIMARY KEY AUTOINCREMENT,
                "steamid" TEXT NOT NULL,
                "player_name" TEXT NULL,
                "kind" INTEGER NOT NULL,
                "occurred_at_utc" TEXT NOT NULL,
                "text" TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_mute_attempts_occurred_at_utc"
                ON "mute_attempts" ("occurred_at_utc");
            CREATE TABLE IF NOT EXISTS "player_session_log" (
                "id" INTEGER NOT NULL CONSTRAINT "PK_player_session_log" PRIMARY KEY AUTOINCREMENT,
                "steamid" TEXT NOT NULL,
                "name" TEXT NOT NULL,
                "ip_address" TEXT NOT NULL,
                "event" INTEGER NOT NULL,
                "occurred_at_utc" TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_player_session_log_occurred_at_utc_id"
                ON "player_session_log" ("occurred_at_utc" DESC, "id" DESC);
            """);

        if (!HasColumn(transaction, "bans", "issuer_id"))
            Database.ExecuteSqlRaw("""ALTER TABLE "bans" ADD COLUMN "issuer_id" TEXT NULL""");
        if (!HasColumn(transaction, "mutes", "issuer_id"))
            Database.ExecuteSqlRaw("""ALTER TABLE "mutes" ADD COLUMN "issuer_id" TEXT NULL""");
        if (!HasColumn(transaction, "bans", "revoked_at"))
            Database.ExecuteSqlRaw("""ALTER TABLE "bans" ADD COLUMN "revoked_at" INTEGER NULL""");
        if (!HasColumn(transaction, "mutes", "revoked_at"))
            Database.ExecuteSqlRaw("""ALTER TABLE "mutes" ADD COLUMN "revoked_at" INTEGER NULL""");

        if (!HasColumn(transaction, "bans", "expires_at"))
        {
            Database.ExecuteSqlRaw("""ALTER TABLE "bans" ADD COLUMN "expires_at" INTEGER NULL""");
            foreach (Ban ban in Bans.Where(ban => ban.Duration != null).ToList())
                ban.ExpiresAt = ban.StartedAt + ban.Duration;
        }

        if (!HasColumn(transaction, "mutes", "expires_at"))
        {
            Database.ExecuteSqlRaw("""ALTER TABLE "mutes" ADD COLUMN "expires_at" INTEGER NULL""");
            foreach (Mute mute in Mutes.Where(mute => mute.Duration != null).ToList())
                mute.ExpiresAt = mute.StartedAt + mute.Duration;
        }

        using (DbCommand command = Database.GetDbConnection().CreateCommand())
        {
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = """PRAGMA table_info("Reports")""";
            bool hasDeliveryColumn = false;
            bool hasOutcomeColumn = false;
            bool hasReplyIsReviewColumn = false;
            using (DbDataReader reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (reader.GetString(1) == "ReplyDeliveredAtUtc") hasDeliveryColumn = true;
                    if (reader.GetString(1) == "Accepted") hasOutcomeColumn = true;
                    if (reader.GetString(1) == "ReplyIsReview") hasReplyIsReviewColumn = true;
                }
            }
            if (!hasDeliveryColumn)
                Database.ExecuteSqlRaw("""ALTER TABLE "Reports" ADD COLUMN "ReplyDeliveredAtUtc" TEXT NULL""");
            if (!hasOutcomeColumn)
                Database.ExecuteSqlRaw("""ALTER TABLE "Reports" ADD COLUMN "Accepted" INTEGER NULL""");
            if (!hasReplyIsReviewColumn)
                Database.ExecuteSqlRaw("""ALTER TABLE "Reports" ADD COLUMN "ReplyIsReview" INTEGER NOT NULL DEFAULT 0""");
        }

        using (DbCommand command = Database.GetDbConnection().CreateCommand())
        {
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = """PRAGMA table_info("announcement_reads")""";
            bool hasPlayerName = false;
            bool hasReadAt = false;
            using (DbDataReader reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (reader.GetString(1) == "PlayerName") hasPlayerName = true;
                    if (reader.GetString(1) == "ReadAtUtc") hasReadAt = true;
                }
            }
            if (!hasPlayerName)
                Database.ExecuteSqlRaw("""ALTER TABLE "announcement_reads" ADD COLUMN "PlayerName" TEXT NULL""");
            if (!hasReadAt)
                Database.ExecuteSqlRaw("""ALTER TABLE "announcement_reads" ADD COLUMN "ReadAtUtc" TEXT NULL""");
        }

        Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_Reports_ReporterSteamId_Handled_ReplyDeliveredAtUtc"
                ON "Reports" ("ReporterSteamId", "Handled", "ReplyDeliveredAtUtc");
            CREATE INDEX IF NOT EXISTS "IX_Reports_Handled_CreatedAtUtc_Id"
                ON "Reports" ("Handled", "CreatedAtUtc" DESC, "Id" DESC);
            CREATE INDEX IF NOT EXISTS "IX_announcement_reads_AnnouncementId_ReadAtUtc_SteamId"
                ON "announcement_reads" ("AnnouncementId", "ReadAtUtc" DESC, "SteamId");
            CREATE INDEX IF NOT EXISTS "IX_bans_revoked_at_expires_at"
                ON "bans" ("revoked_at", "expires_at");
            CREATE INDEX IF NOT EXISTS "IX_bans_issuer_id_started_at"
                ON "bans" ("issuer_id", "started_at");
            CREATE INDEX IF NOT EXISTS "IX_mutes_revoked_at_expires_at"
                ON "mutes" ("revoked_at", "expires_at");
            CREATE INDEX IF NOT EXISTS "IX_mutes_issuer_id"
                ON "mutes" ("issuer_id");
            """);

        SaveChanges();
        transaction.Commit();
        InitializeGameVotes();
    }

    private bool HasColumn(IDbContextTransaction transaction, string table, string column)
    {
        using DbCommand command = Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = table switch
        {
            "bans" => """PRAGMA table_info("bans")""",
            "mutes" => """PRAGMA table_info("mutes")""",
            "game_ballots" => """PRAGMA table_info("game_ballots")""",
            "game_votes" => """PRAGMA table_info("game_votes")""",
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetString(1) == column) return true;
        }
        return false;
    }

    private static GameVoteSettings ReadVoteSettings(string json)
    {
        using var document = JsonDocument.Parse(json);
        var value = document.RootElement;
        var settings = value.Deserialize<GameVoteSettings>()!;
        if (!value.TryGetProperty(nameof(settings.ParticipationPercent), out _))
            settings.ParticipationPercent = ReadLegacyVotePercent(value, "Participation", settings.ParticipationPercent);
        if (!value.TryGetProperty(nameof(settings.ApprovalPercent), out _))
            settings.ApprovalPercent = ReadLegacyVotePercent(value, "Approval", settings.ApprovalPercent);
        return settings;
    }

    private static int ReadLegacyVotePercent(JsonElement value, string threshold, int fallback)
    {
        if (!value.TryGetProperty(threshold + "Numerator", out var numerator) || !numerator.TryGetInt32(out int n) ||
            !value.TryGetProperty(threshold + "Denominator", out var denominator) || !denominator.TryGetInt32(out int d) ||
            n <= 0 || d < n) return fallback;
        return Math.Clamp((int)((100L * n + d / 2) / d), 1, 100);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<GameBallot>().HasKey(ballot => new { ballot.VoteId, ballot.SteamId });
        modelBuilder.Entity<GameVote>(entity =>
        {
            entity.HasMany(vote => vote.Ballots).WithOne().HasForeignKey(ballot => ballot.VoteId);
            entity.HasIndex(vote => new { vote.Result, vote.Id });
            entity.HasIndex(vote => new { vote.InitiatorId, vote.Id });
            entity.Property(vote => vote.KickRules).HasConversion(
                rules => JsonSerializer.Serialize(rules, (JsonSerializerOptions?)null),
                json => ReadVoteSettings(json));
        });
        modelBuilder.Entity<GameVoteSettingsRow>().Property(row => row.Settings).HasConversion(
            settings => JsonSerializer.Serialize(settings, (JsonSerializerOptions?)null),
            json => ReadVoteSettings(json));
        modelBuilder.Entity<Report>().Property(report => report.ReplyIsReview).HasDefaultValue(false);
        modelBuilder.Entity<Announcement>().ToTable("announcements");
        modelBuilder.Entity<AnnouncementRead>(entity =>
        {
            entity.ToTable("announcement_reads");
            entity.HasKey(read => new { read.SteamId, read.AnnouncementId });
        });
        modelBuilder.Entity<PlayerSessionEntry>(entity =>
        {
            entity.ToTable("player_session_log");
            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.Id).HasColumnName("id");
            entity.Property(entry => entry.SteamId).HasColumnName("steamid");
            entity.Property(entry => entry.Name).HasColumnName("name");
            entity.Property(entry => entry.IpAddress).HasColumnName("ip_address");
            entity.Property(entry => entry.Event).HasColumnName("event");
            entity.Property(entry => entry.OccurredAtUtc)
                .HasColumnName("occurred_at_utc")
                .HasConversion(time => time, time => DateTime.SpecifyKind(time, DateTimeKind.Utc));
            entity.HasIndex(entry => new { entry.OccurredAtUtc, entry.Id }).IsDescending();
        });

        modelBuilder.Entity<MuteAttempt>(entity =>
        {
            entity.ToTable("mute_attempts");
            entity.HasKey(attempt => attempt.Id);
            entity.Property(attempt => attempt.Id).HasColumnName("id");
            entity.Property(attempt => attempt.SteamId).HasColumnName("steamid").IsRequired();
            entity.Property(attempt => attempt.PlayerName).HasColumnName("player_name");
            entity.Property(attempt => attempt.Kind).HasColumnName("kind");
            entity.Property(attempt => attempt.OccurredAtUtc)
                .HasColumnName("occurred_at_utc")
                .HasConversion(time => time, time => DateTime.SpecifyKind(time, DateTimeKind.Utc));
            entity.Property(attempt => attempt.Text).HasColumnName("text");
        });

        modelBuilder.Entity<Mute>(entity =>
        {
            entity.ToTable("mutes");
            entity.HasKey(mute => mute.Id);
            entity.Property(mute => mute.Id).HasColumnName("id");
            entity.Property(mute => mute.IssuerId).HasColumnName("issuer_id");
            entity.Property(mute => mute.SteamId)
                .HasColumnName("steamid")
                .HasMaxLength(64)
                .IsRequired();
            entity.Property(mute => mute.Kind)
                .HasColumnName("kind")
                .IsRequired();
            entity.Property(mute => mute.Reason)
                .HasColumnName("reason")
                .IsRequired();
            entity.Property(mute => mute.Duration)
                .HasColumnName("duration")
                .HasConversion(
                    duration => duration.HasValue ? duration.Value.Ticks : (long?)null,
                    ticks => ticks.HasValue ? TimeSpan.FromTicks(ticks.Value) : null);
            entity.Property(mute => mute.StartedAt)
                .HasColumnName("started_at")
                .HasConversion(time => time, time => DateTime.SpecifyKind(time, DateTimeKind.Utc))
                .IsRequired();
            entity.Property(mute => mute.ExpiresAt)
                .HasColumnName("expires_at")
                .HasConversion(
                    expiry => expiry.HasValue ? expiry.Value.Ticks : (long?)null,
                    ticks => ticks.HasValue ? new DateTime(ticks.Value, DateTimeKind.Utc) : null);
            entity.Property(mute => mute.RevokedAt)
                .HasColumnName("revoked_at")
                .HasConversion(
                    revokedAt => revokedAt.HasValue ? revokedAt.Value.Ticks : (long?)null,
                    ticks => ticks.HasValue ? new DateTime(ticks.Value, DateTimeKind.Utc) : null);
            entity.HasIndex(mute => new { mute.SteamId, mute.Kind });
        });

        modelBuilder.Entity<Ban>(entity =>
        {
            entity.ToTable("bans");
            entity.HasKey(ban => ban.Id);
            entity.Property(ban => ban.IssuerId).HasColumnName("issuer_id");

            entity.Property(ban => ban.SteamId)
                .HasColumnName("steamid")
                .HasMaxLength(64)
                .IsRequired();
            entity.Property(ban => ban.Reason)
                .HasColumnName("reason")
                .IsRequired();
            entity.Property(ban => ban.Duration)
                .HasColumnName("duration")
                .HasConversion(
                    duration => duration.HasValue ? duration.Value.Ticks : (long?)null,
                    ticks => ticks.HasValue ? TimeSpan.FromTicks(ticks.Value) : null);
            entity.Property(ban => ban.StartedAt)
                .HasColumnName("started_at")
                .HasConversion(time => time, time => DateTime.SpecifyKind(time, DateTimeKind.Utc))
                .IsRequired();
            entity.Property(ban => ban.ExpiresAt)
                .HasColumnName("expires_at")
                .HasConversion(
                    expiry => expiry.HasValue ? expiry.Value.Ticks : (long?)null,
                    ticks => ticks.HasValue ? new DateTime(ticks.Value, DateTimeKind.Utc) : null);
            entity.Property(ban => ban.RevokedAt)
                .HasColumnName("revoked_at")
                .HasConversion(
                    revokedAt => revokedAt.HasValue ? revokedAt.Value.Ticks : (long?)null,
                    ticks => ticks.HasValue ? new DateTime(ticks.Value, DateTimeKind.Utc) : null);

            entity.HasIndex(ban => ban.SteamId);
        });
    }

    public IQueryable<Ban> ActiveBans(DateTime utcNow) =>
        Bans.AsNoTracking().Where(ban => ban.RevokedAt == null && (ban.ExpiresAt == null || ban.ExpiresAt > utcNow));

    public IQueryable<Ban> ExpiredBans(DateTime utcNow) =>
        Bans.AsNoTracking().Where(ban => ban.RevokedAt == null && ban.ExpiresAt != null && ban.ExpiresAt <= utcNow);

    public IQueryable<Ban> RevokedBans() => Bans.AsNoTracking().Where(ban => ban.RevokedAt != null);

    public IQueryable<Mute> ActiveMutes(DateTime utcNow) =>
        Mutes.AsNoTracking().Where(mute => mute.RevokedAt == null && (mute.ExpiresAt == null || mute.ExpiresAt > utcNow));

    public IQueryable<Mute> ExpiredMutes(DateTime utcNow) =>
        Mutes.AsNoTracking().Where(mute => mute.RevokedAt == null && mute.ExpiresAt != null && mute.ExpiresAt <= utcNow);

    public IQueryable<Mute> RevokedMutes() => Mutes.AsNoTracking().Where(mute => mute.RevokedAt != null);

    internal void InitializeGameVotes()
    {
        using var transaction = Database.BeginTransaction();
        Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "game_votes" (
                "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "Kind" INTEGER NOT NULL,
                "TargetId" TEXT NULL, "TargetName" TEXT NULL, "InitiatorId" TEXT NULL,
                "Initiator" TEXT NOT NULL, "Question" TEXT NOT NULL, "Description" TEXT NULL,
                "StartedAtUtc" TEXT NOT NULL, "DeadlineUtc" TEXT NOT NULL, "EndedAtUtc" TEXT NULL,
                "Eligible" INTEGER NOT NULL, "Result" INTEGER NOT NULL, "HandledBy" TEXT NULL,
                "KickRules" TEXT NULL, "BroadcastOnStart" INTEGER NOT NULL, "ShowOnJoin" INTEGER NOT NULL,
                "PublicBallots" INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS "game_ballots" (
                "VoteId" INTEGER NOT NULL, "SteamId" TEXT NOT NULL, "Yes" INTEGER NOT NULL,
                "PlayerName" TEXT NULL,
                PRIMARY KEY ("VoteId", "SteamId"),
                FOREIGN KEY ("VoteId") REFERENCES "game_votes" ("Id") ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS "game_vote_settings" (
                "Id" INTEGER NOT NULL PRIMARY KEY, "Settings" TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_game_votes_Result_Id" ON "game_votes" ("Result", "Id");
            CREATE INDEX IF NOT EXISTS "IX_game_votes_InitiatorId_Id" ON "game_votes" ("InitiatorId", "Id");
            """);
        if (!HasColumn(transaction, "game_ballots", "PlayerName"))
            Database.ExecuteSqlRaw("""ALTER TABLE "game_ballots" ADD COLUMN "PlayerName" TEXT NULL""");
        if (!HasColumn(transaction, "game_votes", "PublicBallots"))
            Database.ExecuteSqlRaw("""ALTER TABLE "game_votes" ADD COLUMN "PublicBallots" INTEGER NOT NULL DEFAULT 0""");
        transaction.Commit();
    }

    public static WebPortalDbContext Create(string databasePath)
    {
        string fullPath = Path.GetFullPath(databasePath);
        DbContextOptions<WebPortalDbContext> options = OptionsCache.GetOrAdd(fullPath, static normalizedPath =>
        {
            string? directory = Path.GetDirectoryName(normalizedPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            SqliteConnectionStringBuilder connectionString = new()
            {
                DataSource = normalizedPath,
                DefaultTimeout = 30
            };

            return new DbContextOptionsBuilder<WebPortalDbContext>()
                .UseSqlite(connectionString.ToString())
                .Options;
        });

        return new WebPortalDbContext(options);
    }
}
