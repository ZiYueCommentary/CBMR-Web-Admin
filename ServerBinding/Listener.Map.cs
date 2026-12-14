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

using CbmrWebAdmin.Shared;
using CCB.Extensions;
using CCB.Internal;

namespace CbmrWebAdmin.ServerBinding;

public static partial class Listener
{
    private const int MaxAdjacentDirections = 4;
    private static readonly Lock MapCacheLock = new();
    private static MapLayoutResponse? _cachedMapLayout;
    private static HashSet<int>? _cachedConnectionDoorIndices;

    internal static void InvalidateMapLayoutCache()
    {
        lock (MapCacheLock)
        {
            _cachedMapLayout = null;
            _cachedConnectionDoorIndices = null;
        }
    }

    private static PipeEnvelope HandleGetMapLayout(PipeEnvelope request)
    {
        MapLayoutResponse layout = MainThreadContext.RunOnMainThread(GetOrBuildMapLayoutOnMainThread);
        return PipeEnvelope.CreateResponse(request, layout);
    }

    private static PipeEnvelope HandleGetMapSnapshot(PipeEnvelope request)
    {
        HashSet<int>? doorFilter;
        lock (MapCacheLock)
        {
            doorFilter = _cachedConnectionDoorIndices;
        }

        MapSnapshotResponse snapshot = MainThreadContext.RunOnMainThread(() => BuildMapSnapshotOnMainThread(doorFilter));
        return PipeEnvelope.CreateResponse(request, snapshot);
    }

    private static MapLayoutResponse GetOrBuildMapLayoutOnMainThread()
    {
        string seed = GlobalProperties.Server.mapseed ?? string.Empty;
        lock (MapCacheLock)
        {
            if (_cachedMapLayout is { Rooms.Count: > 0 } cached &&
                string.Equals(cached.MapSeed, seed, StringComparison.Ordinal))
            {
                return cached;
            }
        }

        List<MapRoomNode> roomNodes = [];
        List<Room> validRooms = [];
        HashSet<int> validRoomIndices = [];

        foreach (Room room in Room.List())
        {
            if (room.Opaque.Pointer == 0) continue;

            Entity entity = room.GetEntity();
            if (entity.Opaque.Pointer == 0) continue;

            int index = room.GetIndex();
            if (!validRoomIndices.Add(index)) continue;

            float x = entity.PositionX(true, 1f);
            float y = entity.PositionY(true, 1f);
            float z = entity.PositionZ(true, 1f);
            int zone = GlobalProperties.World.GetZone(x, y, z);

            roomNodes.Add(new MapRoomNode
            {
                Index = index,
                Identifier = room.GetIdentifier(),
                Name = room.GetName() ?? string.Empty,
                X = x,
                Z = z,
                Zone = zone
            });
            validRooms.Add(room);
        }

        List<MapConnection> connections = [];
        HashSet<(int, int)> seenEdges = [];
        HashSet<int> connectionDoorIndices = [];

        foreach (Room room in validRooms)
        {
            int fromIndex = room.GetIndex();
            for (int direction = 0; direction < MaxAdjacentDirections; direction++)
            {
                Room adjacent = room.GetAdjacentRoom(direction);
                if (adjacent.Opaque.Pointer == 0) continue;

                int toIndex = adjacent.GetIndex();
                if (toIndex == fromIndex || !validRoomIndices.Contains(toIndex)) continue;

                (int a, int b) = fromIndex < toIndex ? (fromIndex, toIndex) : (toIndex, fromIndex);
                if (!seenEdges.Add((a, b))) continue;

                Door adjacentDoor = room.GetAdjacentDoor(direction);
                int? doorIndex = adjacentDoor.Opaque.Pointer != 0 ? adjacentDoor.GetIndex() : null;
                if (doorIndex is { } validDoorIndex)
                {
                    connectionDoorIndices.Add(validDoorIndex);
                }

                connections.Add(new MapConnection
                {
                    FromRoomIndex = a,
                    ToRoomIndex = b,
                    DoorIndex = doorIndex
                });
            }
        }

        MapLayoutResponse layout = new()
        {
            MapSeed = seed,
            Rooms = roomNodes,
            Connections = connections
        };

        lock (MapCacheLock)
        {
            _cachedMapLayout = layout;
            _cachedConnectionDoorIndices = connectionDoorIndices;
        }

        return layout;
    }

    private static MapSnapshotResponse BuildMapSnapshotOnMainThread(HashSet<int>? doorFilter)
    {
        List<MapPlayerMarker> players = [];
        foreach (Player player in Player.List())
        {
            if (player.Opaque.Pointer == 0) continue;

            player.GetNetworkPosition(out float x, out float y, out float z);
            if (x == 0f && y == 0f && z == 0f)
            {
                Entity entity = player.GetEntity();
                if (entity.Opaque.Pointer != 0)
                {
                    x = entity.PositionX(true, 1f);
                    y = entity.PositionY(true, 1f);
                    z = entity.PositionZ(true, 1f);
                }
            }

            player.GetNetworkRotation(out _, out float yaw);
            Room room = player.GetRoom();
            bool hasRoom = room.Opaque.Pointer != 0;

            players.Add(new MapPlayerMarker
            {
                Index = player.GetIndex(),
                SteamId = player.GetSteamID() ?? string.Empty,
                Name = player.GetName() ?? string.Empty,
                X = x,
                Z = z,
                Yaw = yaw,
                RoomIndex = hasRoom ? room.GetIndex() : null,
                RoomName = hasRoom ? room.GetName() : null,
                Zone = GlobalProperties.World.GetZone(x, y, z),
                IsDead = player.IsDead(),
                SpectateMode = player.GetSpectateMode()
            });
        }

        List<MapDoorState> doors = [];
        foreach (Door door in Door.List())
        {
            if (door.Opaque.Pointer == 0) continue;

            int index = door.GetIndex();
            if (doorFilter is { Count: > 0 } && !doorFilter.Contains(index)) continue;

            doors.Add(new MapDoorState
            {
                Index = index,
                IsOpened = door.IsOpened(),
                IsBroken = door.IsBreak(),
                LockState = door.GetLockState()
            });
        }

        return new MapSnapshotResponse
        {
            Players = players,
            Doors = doors
        };
    }
}
