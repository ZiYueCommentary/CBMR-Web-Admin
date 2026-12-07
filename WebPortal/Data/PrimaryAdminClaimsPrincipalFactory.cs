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

using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CbmrWebAdmin.WebPortal.Data;

public sealed class PrimaryAdminClaimsPrincipalFactory(
    UserManager<ApplicationUser> userManager,
    IOptions<IdentityOptions> optionsAccessor)
    : UserClaimsPrincipalFactory<ApplicationUser>(userManager, optionsAccessor)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        ClaimsIdentity identity = await base.GenerateClaimsAsync(user);
        if (user.IsPrimaryAdmin)
        {
            identity.AddClaim(new Claim(AdminPermissions.PrimaryAdminClaim, "true"));
        }
        else if (user.IsPatroller)
        {
            identity.AddClaim(new Claim(AdminPermissions.PatrollerClaim, "true"));
        }
        else if (user.IsOperator)
        {
            identity.AddClaim(new Claim(AdminPermissions.OperatorClaim, "true"));
        }

        return identity;
    }
}