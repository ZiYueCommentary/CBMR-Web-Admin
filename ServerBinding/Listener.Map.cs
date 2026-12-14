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
using CCB;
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

    internal static void InvalidateMapLayoutCache()
    {
        lock (MapCacheLock)
        {
            _cachedMapLayout = null;
        }
    }

    private static PipeEnvelope HandleGetMapLayout(PipeEnvelope request)
    {
        MapLayoutResponse layout = MainThreadContext.RunOnMainThread(GetOrBuildMapLayoutOnMainThread);
        return PipeEnvelope.CreateResponse(request, layout);
    }

    private static PipeEnvelope HandleGetMapSnapshot(PipeEnvelope request)
    {
        return PipeEnvelope.CreateResponse(request, new MapSnapshotResponse());
    }

    private static MapLayoutResponse GetOrBuildMapLayoutOnMainThread()
    {
        lock (MapCacheLock)
        {
            if (_cachedMapLayout is { Rooms.Count: > 0 } cached)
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

                connections.Add(new MapConnection
                {
                    FromRoomIndex = a,
                    ToRoomIndex = b,
                    DoorIndex = null
                });
            }
        }

        MapLayoutResponse layout = new()
        {
            MapSeed = string.Empty,
            Rooms = roomNodes,
            Connections = connections
        };

        lock (MapCacheLock)
        {
            _cachedMapLayout = layout;
        }

        return layout;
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
