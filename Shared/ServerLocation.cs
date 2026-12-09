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

using MessagePack;

namespace CbmrWebAdmin.Shared;

[MessagePackObject]
public class ServerLocation
{
    [Key(0)] public string Path { get; set; } = string.Empty;
    [Key(1)] public string Version { get; set; } = string.Empty;
    [Key(2)] public string? WorkingDirectory { get; set; }
    [Key(3)] public string[]? Arguments { get; set; }
    [Key(4)] public int ProcessId { get; set; }
    [Key(5)] public DateTime ProcessStartedAtUtc { get; set; }
    [Key(6)] public string? WineVersion { get; set; }
    [Key(7)] public string? WinePrefix { get; set; }
    [Key(8)] public string? UnixPath { get; set; }
}