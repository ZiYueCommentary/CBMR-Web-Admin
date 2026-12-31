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

using System.Globalization;
using CbmrWebAdmin.WebPortal.Data;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace CbmrWebAdmin.WebPortal;

public sealed class CircuitCulture
{
    private CultureInfo _culture = CultureInfo.CurrentCulture;
    private CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    public CultureInfo Culture => Volatile.Read(ref _culture);
    public CultureInfo UICulture => Volatile.Read(ref _uiCulture);

    public void Set(string? cultureName)
    {
        if (!AccountPreferences.TryMatchSupportedCulture(cultureName, out string matched))
            return;

        CultureInfo info = CultureInfo.GetCultureInfo(matched);
        Volatile.Write(ref _culture, info);
        Volatile.Write(ref _uiCulture, info);
        ApplyToCurrentContext();
    }

    public void ApplyToCurrentContext()
    {
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.CurrentUICulture = UICulture;
    }

    public Action Wrap(Action action) => () =>
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        CultureInfo previousUICulture = CultureInfo.CurrentUICulture;
        ApplyToCurrentContext();
        try
        {
            action();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUICulture;
        }
    };

    public Func<Task> Wrap(Func<Task> action) => async () =>
    {
        ApplyToCurrentContext();
        await action();
    };
}

internal sealed class CircuitCultureHandler(CircuitCulture circuitCulture) : CircuitHandler
{
    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(
        Func<CircuitInboundActivityContext, Task> next)
    {
        return async context =>
        {
            circuitCulture.ApplyToCurrentContext();
            await next(context);
        };
    }
}
