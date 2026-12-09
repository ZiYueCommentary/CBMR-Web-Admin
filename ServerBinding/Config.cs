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

using CCB;
using CbmrWebAdmin.Shared;

namespace CbmrWebAdmin.ServerBinding;

public record Config(string? PipeName)
{
    public const string Name = "webadmin.json";

    public const ConfigFileType Type = ConfigFileType.Json;

    public string DatabasePath { get; init; } = "Data/webportal.db";
    public string BindingTransport { get; init; } = "NamedPipe";
    public BindingTcpSettings? BindingTcp { get; init; }

    public static Config Default { get; } = new Config(PipeNames.Default);
}