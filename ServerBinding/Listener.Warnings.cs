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

using CbmrWebAdmin.ServerBinding.Data;
using CbmrWebAdmin.Shared;
using CbmrWebAdmin.Shared.Requests;

namespace CbmrWebAdmin.ServerBinding;

public static partial class Listener
{
    private static async Task<PipeEnvelope> HandleWarnPlayerAsync(PipeEnvelope request, string path,
        PlayerLanguageSettings language, CancellationToken token)
    {
        WarnPlayerRequest input = request.DeserializePayload<WarnPlayerRequest>();
        if (string.IsNullOrWhiteSpace(input.SteamId) || input.SteamId.Trim().Length > 64)
            return PipeEnvelope.CreateError(request, "A SteamID of at most 64 characters is required.");
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 2000 ||
            string.IsNullOrWhiteSpace(input.IssuedBy) || input.IssuedBy.Trim().Length > 256)
            return PipeEnvelope.CreateError(request, "A warning reason of at most 2000 characters and an issuer are required.");

        await using WebPortalDbContext database = WebPortalDbContext.Create(path);
        PlayerWarning warning = new()
        {
            SteamId = input.SteamId.Trim(),
            Reason = input.Reason.Trim(),
            IssuedBy = input.IssuedBy.Trim(),
            IssuedAtUtc = DateTime.UtcNow
        };
        database.Warnings.Add(warning);
        await database.SaveChangesAsync(token);

        bool delivered = await WarningDelivery.DeliverAsync(path, warning.SteamId, language, token, warning.Id);
        return PipeEnvelope.CreateResponse(request, new WarnPlayerResponse { DeliveredImmediately = delivered });
    }
}
