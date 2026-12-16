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
public class MapLayoutResponse
{
    [Key(0)] public string MapSeed { get; set; } = string.Empty;
    [Key(1)] public List<MapRoomNode> Rooms { get; set; } = [];
    [Key(2)] public List<MapConnection> Connections { get; set; } = [];
    [Key(3)] public Guid LayoutId { get; set; }
}

[MessagePackObject]
public class MapRoomNode
{
    [Key(0)] public int Index { get; set; }
    [Key(1)] public int Identifier { get; set; }
    [Key(2)] public string Name { get; set; } = string.Empty;
    [Key(3)] public float X { get; set; }
    [Key(4)] public float Z { get; set; }
    [Key(5)] public int Zone { get; set; }
}

[MessagePackObject]
public class MapConnection
{
    [Key(0)] public int FromRoomIndex { get; set; }
    [Key(1)] public int ToRoomIndex { get; set; }
    [Key(2)] public int? DoorIndex { get; set; }
}

[MessagePackObject]
public class MapSnapshotResponse
{
    [Key(0)] public List<MapPlayerMarker> Players { get; set; } = [];
    [Key(1)] public List<MapDoorState> Doors { get; set; } = [];
}

[MessagePackObject]
public class MapPlayerMarker
{
    [Key(0)] public int Index { get; set; }
    [Key(1)] public string SteamId { get; set; } = string.Empty;
    [Key(2)] public string Name { get; set; } = string.Empty;
    [Key(3)] public float X { get; set; }
    [Key(4)] public float Z { get; set; }
    [Key(5)] public float Yaw { get; set; }
    [Key(6)] public int? RoomIndex { get; set; }
    [Key(7)] public string? RoomName { get; set; }
    [Key(8)] public int Zone { get; set; }
    [Key(9)] public bool IsDead { get; set; }
    [Key(10)] public int SpectateMode { get; set; }
}

[MessagePackObject]
public class MapDoorState
{
    [Key(0)] public int Index { get; set; }
    [Key(1)] public bool IsOpened { get; set; }
    [Key(2)] public bool IsBroken { get; set; }
    [Key(3)] public int LockState { get; set; }
}

public enum MapDoorAction : byte
{
    Open,
    Close,
    Lock,
    Unlock
}

[MessagePackObject]
public class SetMapDoorRequest
{
    [Key(0)] public Guid LayoutId { get; set; }
    [Key(1)] public int DoorIndex { get; set; }
    [Key(2)] public MapDoorAction Action { get; set; }
}
