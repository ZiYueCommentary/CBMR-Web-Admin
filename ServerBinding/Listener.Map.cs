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
    private const int DefaultMapGridSize = 21;
    private const int MinMapGridSize = 6;
    private const int MaxMapGridSize = 28;
    private const float RoomSpacing = 8.0f;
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

    private static async Task<PipeEnvelope> HandleGetMapLayoutAsync(PipeEnvelope request, CancellationToken cancellationToken)
    {
        MapLayoutResponse layout = new();
        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            layout = GetOrBuildMapLayoutOnMainThread();
        }, cancellationToken);
        return PipeEnvelope.CreateResponse(request, layout);
    }

    private static async Task<PipeEnvelope> HandleGetMapSnapshotAsync(PipeEnvelope request, CancellationToken cancellationToken)
    {
        MapSnapshotResponse snapshot = new();
        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            HashSet<int>? doorFilter;
            lock (MapCacheLock)
            {
                doorFilter = _cachedConnectionDoorIndices;
            }
            if (doorFilter is null)
            {
                _ = GetOrBuildMapLayoutOnMainThread();
                lock (MapCacheLock)
                {
                    doorFilter = _cachedConnectionDoorIndices;
                }
            }
            snapshot = BuildMapSnapshotOnMainThread(doorFilter);
        }, cancellationToken);
        return PipeEnvelope.CreateResponse(request, snapshot);
    }

    private static async Task<PipeEnvelope> HandleSetMapDoorAsync(PipeEnvelope request, CancellationToken cancellationToken)
    {
        SetMapDoorRequest command = request.DeserializePayload<SetMapDoorRequest>();
        await MainThreadContext.RunOnMainThreadAsync(ct =>
        {
            ct.ThrowIfCancellationRequested();
            lock (MapCacheLock)
            {
                if (_cachedMapLayout is not { } layout || layout.LayoutId != command.LayoutId ||
                    !string.Equals(layout.MapSeed, GlobalProperties.Server.mapseed ?? string.Empty, StringComparison.Ordinal) ||
                    _cachedConnectionDoorIndices?.Contains(command.DoorIndex) != true)
                {
                    throw new InvalidOperationException("The door does not belong to the current map layout.");
                }
            }

            foreach (Door door in Door.List())
            {
                if (door.Opaque.Pointer == 0 || door.GetIndex() != command.DoorIndex) continue;
                if (door.IsBreak()) throw new InvalidOperationException("The door is broken.");

                switch (command.Action)
                {
                    case MapDoorAction.Open:
                    case MapDoorAction.Close:
                        door.SetOpen(command.Action == MapDoorAction.Open);
                        break;
                    case MapDoorAction.Lock:
                        if (door.GetLockState() == 0) door.SetLockState(1);
                        break;
                    case MapDoorAction.Unlock:
                        door.SetLockState(0);
                        break;
                    default:
                        throw new InvalidDataException("Unknown door action.");
                }
                return;
            }

            throw new InvalidOperationException("The door is no longer available.");
        }, cancellationToken);
        return PipeEnvelope.CreateResponse(request);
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

        (int zoneTransition0, int zoneTransition1) = GetZoneTransitions();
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
            float z = entity.PositionZ(true, 1f);
            int zone = GetZone(z, zoneTransition0, zoneTransition1);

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
            LayoutId = Guid.NewGuid(),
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
        (int zoneTransition0, int zoneTransition1) = GetZoneTransitions();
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
                Zone = GetZone(z, zoneTransition0, zoneTransition1),
                IsDead = player.IsDead(),
                SpectateMode = player.GetSpectateMode()
            });
        }

        List<MapDoorState> doors = [];
        foreach (Door door in Door.List())
        {
            if (door.Opaque.Pointer == 0) continue;

            int index = door.GetIndex();
            if (doorFilter is not null && !doorFilter.Contains(index)) continue;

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

    // Replicates UERM's World::GetZone logic locally because the server's
    // RegisterObjectFunction("World", "... GetZone ...", FuncPtr(GetZone))
    // binds to Math_Core.bb's 1-arg GetZone%(y%) instead of MP_ServerScripts.bb's 4-arg GetZone.
    private static (int Transition0, int Transition1) GetZoneTransitions()
    {
        int rawMapSize = GlobalProperties.Server.mapsize;
        int mapGridSize = rawMapSize > 0
            ? Math.Clamp(rawMapSize, MinMapGridSize, MaxMapGridSize)
            : DefaultMapGridSize;
        int transition0 = (int)MathF.Floor(mapGridSize * (2.0f / 3.0f));
        int transition1 = (int)MathF.Floor(mapGridSize * (1.0f / 3.0f));
        return (transition0, transition1);
    }

    private static int GetZone(float z, int transition0, int transition1)
    {
        float transitionVal = z / RoomSpacing;
        if (transitionVal < transition1) return 2;
        if (transitionVal < transition0) return 1;
        return 0;
    }
}
