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
}
