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

using Microsoft.EntityFrameworkCore;

namespace CbmrWebAdmin.WebPortal.Data;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services)
    {
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await dbContext.Database.EnsureCreatedAsync();
        await dbContext.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;");
        if (await dbContext.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_table_info('AspNetUsers') WHERE name = 'IsPatroller'").SingleAsync() == 0)
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE AspNetUsers ADD COLUMN IsPatroller INTEGER NOT NULL DEFAULT 0");
        if (await dbContext.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_table_info('AspNetUsers') WHERE name = 'IsOperator'").SingleAsync() == 0)
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE AspNetUsers ADD COLUMN IsOperator INTEGER NOT NULL DEFAULT 0");
        if (await dbContext.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_table_info('AspNetUsers') WHERE name = 'PreferredCulture'").SingleAsync() == 0)
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE AspNetUsers ADD COLUMN PreferredCulture TEXT NULL");
        if (await dbContext.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_table_info('AspNetUsers') WHERE name = 'PreferredTimeZoneId'").SingleAsync() == 0)
            await dbContext.Database.ExecuteSqlRawAsync("ALTER TABLE AspNetUsers ADD COLUMN PreferredTimeZoneId TEXT NULL");
        await dbContext.Database.ExecuteSqlRawAsync(ApplicationDbContext.CreatePlayerSteamNotesSql);
        await dbContext.Database.ExecuteSqlRawAsync(ApplicationDbContext.CreatePlayerBehaviorEntriesSql);
        await dbContext.Database.ExecuteSqlRawAsync(ApplicationDbContext.CreateAuditLogsSql);
        await dbContext.Database.ExecuteSqlRawAsync(ApplicationDbContext.CreatePortalSessionsSql);
        if (await dbContext.Database.SqlQueryRaw<int>(ApplicationDbContext.HasAuditLogsIpAddressSql).SingleAsync() == 0)
            await dbContext.Database.ExecuteSqlRawAsync(ApplicationDbContext.AddAuditLogsIpAddressSql);
        await IdentitySeeder.SeedAdminAsync(scope.ServiceProvider);
    }
}