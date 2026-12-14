(() => {
    const instances = new WeakMap();

    const ZONE_STYLES = {
        2: { fill: '#d1e7dd', stroke: '#a3cfbb', accent: '#198754', text: '#0f5132' }, // EZ
        1: { fill: '#fff3cd', stroke: '#ffe69c', accent: '#ffc107', text: '#664d03' }, // HCZ
        0: { fill: '#cfe2ff', stroke: '#9ec5fe', accent: '#0d6efd', text: '#084298' }, // LCZ
        default: { fill: '#e9ecef', stroke: '#ced4da', accent: '#6c757d', text: '#495057' }
    };

    const CARDINAL_DIRS = [
        [1, 0],
        [0, 1],
        [-1, 0],
        [0, -1]
    ];

    function getZoneStyle(zone) {
        return ZONE_STYLES[zone] || ZONE_STYLES.default;
    }

    function roundRectPath(ctx, x, y, w, h, r) {
        const radius = Math.min(r, w / 2, h / 2);
        ctx.beginPath();
        ctx.moveTo(x + radius, y);
        ctx.arcTo(x + w, y, x + w, y + h, radius);
        ctx.arcTo(x + w, y + h, x, y + h, radius);
        ctx.arcTo(x, y + h, x, y, radius);
        ctx.arcTo(x, y, x + w, y, radius);
        ctx.closePath();
    }

    function cellKey(gx, gz) {
        return `${gx},${gz}`;
    }

    function findNearestFreeCell(occupied, startX, startZ) {
        if (!occupied.has(cellKey(startX, startZ))) {
            return { gx: startX, gz: startZ };
        }
        for (let radius = 1; radius <= 64; radius++) {
            for (let dx = -radius; dx <= radius; dx++) {
                const candidates = [
                    [startX + dx, startZ + radius],
                    [startX + dx, startZ - radius]
                ];
                for (const [cx, cz] of candidates) {
                    if (!occupied.has(cellKey(cx, cz))) {
                        return { gx: cx, gz: cz };
                    }
                }
            }
            for (let dz = -radius + 1; dz <= radius - 1; dz++) {
                const candidates = [
                    [startX + radius, startZ + dz],
                    [startX - radius, startZ + dz]
                ];
                for (const [cx, cz] of candidates) {
                    if (!occupied.has(cellKey(cx, cz))) {
                        return { gx: cx, gz: cz };
                    }
                }
            }
        }
        return { gx: startX, gz: startZ };
    }

    function computeBaseStep(rooms, connections, roomByIndex) {
        const edgeDistances = [];
        for (const conn of connections) {
            const a = roomByIndex.get(conn.fromRoomIndex);
            const b = roomByIndex.get(conn.toRoomIndex);
            if (!a || !b) continue;
            const d = Math.hypot(a.x - b.x, a.z - b.z);
            if (d > 0.01) edgeDistances.push(d);
        }

        if (edgeDistances.length > 0) {
            edgeDistances.sort((a, b) => a - b);
            return edgeDistances[Math.floor(edgeDistances.length / 2)];
        }

        const nearest = [];
        for (let i = 0; i < rooms.length; i++) {
            let best = Infinity;
            for (let j = 0; j < rooms.length; j++) {
                if (i === j) continue;
                const d = Math.hypot(rooms[i].x - rooms[j].x, rooms[i].z - rooms[j].z);
                if (d > 0.01 && d < best) best = d;
            }
            if (best < Infinity) nearest.push(best);
        }

        if (nearest.length > 0) {
            nearest.sort((a, b) => a - b);
            return nearest[Math.floor(nearest.length / 2)];
        }

        return 0;
    }

    function organizeLayout(rooms, connections) {
        const posByRoomIndex = new Map();
        if (!rooms || rooms.length === 0) {
            return {
                posByRoomIndex,
                baseStep: 1,
                metrics: { minX: -5, maxX: 5, minZ: -5, maxZ: 5, spacing: 1 }
            };
        }

        const roomByIndex = new Map();
        const adj = new Map();
        for (const r of rooms) {
            roomByIndex.set(r.index, r);
            adj.set(r.index, []);
        }
        for (const c of (connections || [])) {
            if (roomByIndex.has(c.fromRoomIndex) && roomByIndex.has(c.toRoomIndex)) {
                adj.get(c.fromRoomIndex).push(c.toRoomIndex);
                adj.get(c.toRoomIndex).push(c.fromRoomIndex);
            }
        }

        const baseStep = computeBaseStep(rooms, connections || [], roomByIndex);

        // Check whether raw (x, z) coordinates actually separate rooms
        const distinctRaw = new Set();
        if (baseStep > 0.01) {
            const tol = baseStep * 0.25;
            for (const r of rooms) {
                distinctRaw.add(`${Math.round(r.x / tol)},${Math.round(r.z / tol)}`);
            }
        }
        const useRawCoords = baseStep > 0.01 && distinctRaw.size >= Math.max(2, Math.ceil(rooms.length * 0.5));

        // Partition into connected components
        const visited = new Set();
        const components = [];
        for (const r of rooms) {
            if (visited.has(r.index)) continue;
            const comp = [];
            const queue = [r.index];
            visited.add(r.index);
            while (queue.length > 0) {
                const cur = queue.shift();
                comp.push(roomByIndex.get(cur));
                for (const nb of adj.get(cur)) {
                    if (!visited.has(nb)) {
                        visited.add(nb);
                        queue.push(nb);
                    }
                }
            }
            components.push(comp);
        }

        // Largest component (main facility) first
        components.sort((a, b) => b.length - a.length);

        const laidOutComponents = [];

        for (const comp of components) {
            const occupied = new Set();
            const localPos = new Map();

            if (useRawCoords) {
                const anchor = comp[0];
                // Sort deterministically so collision resolution is stable
                const sorted = [...comp].sort((a, b) => (a.z - b.z) || (a.x - b.x) || (a.index - b.index));
                for (const r of sorted) {
                    const idealX = Math.round((r.x - anchor.x) / baseStep);
                    const idealZ = Math.round((r.z - anchor.z) / baseStep);
                    const { gx, gz } = findNearestFreeCell(occupied, idealX, idealZ);
                    occupied.add(cellKey(gx, gz));
                    localPos.set(r.index, { gx, gz });
                }
            } else {
                // Topology-based orthogonal grid BFS layout when raw coordinates are collapsed/missing
                const root = [...comp].sort((a, b) => (adj.get(b.index).length - adj.get(a.index).length) || (a.index - b.index))[0];
                const queue = [root.index];
                occupied.add(cellKey(0, 0));
                localPos.set(root.index, { gx: 0, gz: 0 });

                while (queue.length > 0) {
                    const curIdx = queue.shift();
                    const cur = localPos.get(curIdx);
                    const neighbors = adj.get(curIdx);

                    for (const nbIdx of neighbors) {
                        if (localPos.has(nbIdx)) continue;
                        let placed = null;
                        for (const [dx, dz] of CARDINAL_DIRS) {
                            const nx = cur.gx + dx;
                            const nz = cur.gz + dz;
                            if (!occupied.has(cellKey(nx, nz))) {
                                placed = { gx: nx, gz: nz };
                                break;
                            }
                        }
                        if (!placed) {
                            placed = findNearestFreeCell(occupied, cur.gx, cur.gz);
                        }
                        occupied.add(cellKey(placed.gx, placed.gz));
                        localPos.set(nbIdx, placed);
                        queue.push(nbIdx);
                    }
                }
            }

            let minX = Infinity, maxX = -Infinity, minZ = Infinity, maxZ = -Infinity;
            for (const p of localPos.values()) {
                if (p.gx < minX) minX = p.gx;
                if (p.gx > maxX) maxX = p.gx;
                if (p.gz < minZ) minZ = p.gz;
                if (p.gz > maxZ) maxZ = p.gz;
            }

            laidOutComponents.push({
                comp,
                localPos,
                minX,
                maxX,
                minZ,
                maxZ,
                width: maxX - minX + 1,
                height: maxZ - minZ + 1
            });
        }

        // Pack components: main component at (0, 0), secondary/isolated components neatly stacked to the right
        const main = laidOutComponents[0];
        const mainShiftX = -main.minX;
        const mainShiftZ = -main.minZ;
        for (const r of main.comp) {
            const p = main.localPos.get(r.index);
            posByRoomIndex.set(r.index, {
                x: p.gx + mainShiftX,
                z: p.gz + mainShiftZ,
                rawX: r.x,
                rawZ: r.z
            });
        }

        if (laidOutComponents.length > 1) {
            const gap = 2;
            const shelfStartX = main.width + gap;
            const maxShelfHeight = Math.max(main.height, 8);
            let cursorX = shelfStartX;
            let cursorZ = 0;
            let colMaxWidth = 0;

            for (let i = 1; i < laidOutComponents.length; i++) {
                const c = laidOutComponents[i];
                if (cursorZ > 0 && cursorZ + c.height > maxShelfHeight) {
                    cursorX += colMaxWidth + gap;
                    cursorZ = 0;
                    colMaxWidth = 0;
                }

                const shiftX = cursorX - c.minX;
                const shiftZ = cursorZ - c.minZ;
                for (const r of c.comp) {
                    const p = c.localPos.get(r.index);
                    posByRoomIndex.set(r.index, {
                        x: p.gx + shiftX,
                        z: p.gz + shiftZ,
                        rawX: r.x,
                        rawZ: r.z
                    });
                }

                cursorZ += c.height + 1;
                if (c.width > colMaxWidth) colMaxWidth = c.width;
            }
        }

        let minX = Infinity, maxX = -Infinity, minZ = Infinity, maxZ = -Infinity;
        for (const p of posByRoomIndex.values()) {
            if (p.x < minX) minX = p.x;
            if (p.x > maxX) maxX = p.x;
            if (p.z < minZ) minZ = p.z;
            if (p.z > maxZ) maxZ = p.z;
        }

        return {
            posByRoomIndex,
            baseStep: baseStep > 0.01 ? baseStep : 1,
            metrics: { minX, maxX, minZ, maxZ, spacing: 1 }
        };
    }

    function createInstance(canvas, dotNetRef) {
        const inst = {
            canvas,
            ctx: canvas.getContext('2d'),
            dotNetRef,
            state: null,
            layout: {
                posByRoomIndex: new Map(),
                baseStep: 1,
                metrics: { minX: -5, maxX: 5, minZ: -5, maxZ: 5, spacing: 1 }
            },
            lastLayoutSignature: null,
            hasFitted: false,
            scale: 48,
            offsetX: 0,
            offsetY: 0,
            width: 800,
            height: 520,
            dragging: false,
            dragMoved: false,
            lastPointerX: 0,
            lastPointerY: 0,
            hoveredRoomIndex: null,
            hoveredPlayerSteamId: null,
            hitPlayers: [],
            hitRooms: [],
            resizeObserver: null
        };

        inst.worldToScreen = (gx, gz) => ({
            x: gx * inst.scale + inst.offsetX,
            y: -gz * inst.scale + inst.offsetY
        });

        inst.getPlayerGridPos = (player) => {
            if (player.roomIndex != null) {
                const roomPos = inst.layout.posByRoomIndex.get(player.roomIndex);
                if (roomPos) {
                    const step = inst.layout.baseStep || 1;
                    const dx = Math.max(-0.35, Math.min(0.35, (player.x - roomPos.rawX) / step));
                    const dz = Math.max(-0.35, Math.min(0.35, (player.z - roomPos.rawZ) / step));
                    return { x: roomPos.x + dx, z: roomPos.z + dz };
                }
            }
            return { x: player.x / (inst.layout.baseStep || 1), z: player.z / (inst.layout.baseStep || 1) };
        };

        inst.fitToView = () => {
            const rooms = inst.state?.rooms || [];
            if (rooms.length === 0 || inst.width <= 0 || inst.height <= 0) return;

            const m = inst.layout.metrics;
            const padWorld = 1.0;
            const spanX = Math.max(m.maxX - m.minX + padWorld * 2, 2);
            const spanZ = Math.max(m.maxZ - m.minZ + padWorld * 2, 2);
            const margin = 28;
            const availW = Math.max(inst.width - margin * 2, 120);
            const availH = Math.max(inst.height - margin * 2, 120);

            inst.scale = Math.min(availW / spanX, availH / spanZ, 120);
            const centerX = (m.minX + m.maxX) / 2;
            const centerZ = (m.minZ + m.maxZ) / 2;
            inst.offsetX = inst.width / 2 - centerX * inst.scale;
            inst.offsetY = inst.height / 2 + centerZ * inst.scale;
            inst.hasFitted = true;
        };

        inst.resize = () => {
            const rect = canvas.getBoundingClientRect();
            const w = Math.max(Math.floor(rect.width), 1);
            const h = Math.max(Math.floor(rect.height), 1);
            const dpr = window.devicePixelRatio || 1;
            inst.width = w;
            inst.height = h;
            if (canvas.width !== Math.floor(w * dpr) || canvas.height !== Math.floor(h * dpr)) {
                canvas.width = Math.floor(w * dpr);
                canvas.height = Math.floor(h * dpr);
            }
            inst.ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
            if (!inst.hasFitted && inst.state?.rooms?.length > 0) {
                inst.fitToView();
            }
            inst.render();
        };

        inst.zoomAround = (sx, sy, factor) => {
            const minScale = 10;
            const maxScale = 240;
            const nextScale = Math.min(Math.max(inst.scale * factor, minScale), maxScale);
            const actualFactor = nextScale / inst.scale;
            inst.offsetX = sx - (sx - inst.offsetX) * actualFactor;
            inst.offsetY = sy - (sy - inst.offsetY) * actualFactor;
            inst.scale = nextScale;
            inst.render();
        };

        inst.hitTest = (sx, sy) => {
            for (let i = inst.hitPlayers.length - 1; i >= 0; i--) {
                const p = inst.hitPlayers[i];
                if (Math.hypot(sx - p.x, sy - p.y) <= p.r + 5) {
                    return { kind: 'player', id: p.steamId };
                }
            }
            for (let i = inst.hitRooms.length - 1; i >= 0; i--) {
                const r = inst.hitRooms[i];
                if (sx >= r.x && sx <= r.x + r.w && sy >= r.y && sy <= r.y + r.h) {
                    return { kind: 'room', id: String(r.index) };
                }
            }
            return null;
        };

        inst.onWheel = (e) => {
            e.preventDefault();
            const rect = canvas.getBoundingClientRect();
            const sx = e.clientX - rect.left;
            const sy = e.clientY - rect.top;
            const factor = e.deltaY < 0 ? 1.15 : 1 / 1.15;
            inst.zoomAround(sx, sy, factor);
        };

        inst.onPointerDown = (e) => {
            if (e.button !== 0) return;
            inst.dragging = true;
            inst.dragMoved = false;
            inst.lastPointerX = e.clientX;
            inst.lastPointerY = e.clientY;
            canvas.setPointerCapture(e.pointerId);
            canvas.style.cursor = 'grabbing';
        };

        inst.onPointerMove = (e) => {
            const rect = canvas.getBoundingClientRect();
            const sx = e.clientX - rect.left;
            const sy = e.clientY - rect.top;

            if (inst.dragging) {
                const dx = e.clientX - inst.lastPointerX;
                const dy = e.clientY - inst.lastPointerY;
                if (Math.hypot(dx, dy) > 2) inst.dragMoved = true;
                inst.offsetX += dx;
                inst.offsetY += dy;
                inst.lastPointerX = e.clientX;
                inst.lastPointerY = e.clientY;
                inst.render();
                return;
            }

            const hit = inst.hitTest(sx, sy);
            const nextHoverPlayer = hit?.kind === 'player' ? hit.id : null;
            const nextHoverRoom = hit?.kind === 'room' ? Number(hit.id) : null;
            canvas.style.cursor = hit ? 'pointer' : 'grab';
            if (nextHoverPlayer !== inst.hoveredPlayerSteamId || nextHoverRoom !== inst.hoveredRoomIndex) {
                inst.hoveredPlayerSteamId = nextHoverPlayer;
                inst.hoveredRoomIndex = nextHoverRoom;
                inst.render();
            }
        };

        inst.onPointerUp = (e) => {
            if (!inst.dragging) return;
            inst.dragging = false;
            try { canvas.releasePointerCapture(e.pointerId); } catch { }
            const rect = canvas.getBoundingClientRect();
            const sx = e.clientX - rect.left;
            const sy = e.clientY - rect.top;
            const hit = inst.hitTest(sx, sy);
            canvas.style.cursor = hit ? 'pointer' : 'grab';

            if (!inst.dragMoved && inst.dotNetRef) {
                if (hit) {
                    inst.dotNetRef.invokeMethodAsync('OnMapSelectionChanged', hit.kind, hit.id);
                } else {
                    inst.dotNetRef.invokeMethodAsync('OnMapSelectionChanged', 'none', '');
                }
            }
        };

        inst.render = () => {
            const ctx = inst.ctx;
            const w = inst.width;
            const h = inst.height;
            ctx.clearRect(0, 0, w, h);

            // Light Bootstrap canvas background + subtle grid
            ctx.fillStyle = '#f8f9fa';
            ctx.fillRect(0, 0, w, h);

            const gridStep = 28;
            ctx.strokeStyle = '#e9ecef';
            ctx.lineWidth = 1;
            ctx.beginPath();
            const gxStart = ((inst.offsetX % gridStep) + gridStep) % gridStep;
            const gyStart = ((inst.offsetY % gridStep) + gridStep) % gridStep;
            for (let x = gxStart; x < w; x += gridStep) {
                ctx.moveTo(x + 0.5, 0);
                ctx.lineTo(x + 0.5, h);
            }
            for (let y = gyStart; y < h; y += gridStep) {
                ctx.moveTo(0, y + 0.5);
                ctx.lineTo(w, y + 0.5);
            }
            ctx.stroke();

            inst.hitPlayers = [];
            inst.hitRooms = [];

            const state = inst.state;
            if (!state || !state.rooms || state.rooms.length === 0) {
                ctx.fillStyle = '#6c757d';
                ctx.font = '14px system-ui, -apple-system, "Segoe UI", Roboto, sans-serif';
                ctx.textAlign = 'center';
                ctx.textBaseline = 'middle';
                ctx.fillText(state?.emptyText || '', w / 2, h / 2);
                return;
            }

            const options = state.options || {};
            const search = (options.searchQuery || '').trim().toLowerCase();
            const posMap = inst.layout.posByRoomIndex;

            const doorByIndex = new Map();
            for (const d of (state.doors || [])) {
                doorByIndex.set(d.index, d);
            }

            // Strictly non-overlapping room card size relative to the 1-unit cell size
            const cellPx = inst.scale;
            const nodeW = Math.min(cellPx * 0.76, 150);
            const nodeH = Math.min(cellPx * 0.56, 78);

            // 1. Draw connectivity edges & door markers
            for (const conn of (state.connections || [])) {
                const fromPos = posMap.get(conn.fromRoomIndex);
                const toPos = posMap.get(conn.toRoomIndex);
                if (!fromPos || !toPos) continue;

                const p1 = inst.worldToScreen(fromPos.x, fromPos.z);
                const p2 = inst.worldToScreen(toPos.x, toPos.z);

                const isHighlighted =
                    state.selectedRoomIndex === conn.fromRoomIndex ||
                    state.selectedRoomIndex === conn.toRoomIndex;

                ctx.strokeStyle = isHighlighted ? '#0d6efd' : '#8d99a6';
                ctx.lineWidth = isHighlighted ? Math.max(2, Math.min(3.5, cellPx * 0.06)) : Math.max(1.2, Math.min(2.2, cellPx * 0.04));
                ctx.beginPath();
                ctx.moveTo(p1.x, p1.y);
                ctx.lineTo(p2.x, p2.y);
                ctx.stroke();

                if (options.showDoors && conn.doorIndex != null) {
                    const door = doorByIndex.get(conn.doorIndex);
                    const mx = (p1.x + p2.x) / 2;
                    const my = (p1.y + p2.y) / 2;
                    const size = Math.min(Math.max(cellPx * 0.14, 5), 11);

                    let color = '#6c757d'; // closed
                    if (door) {
                        if (door.isBroken || door.lockState !== 0) {
                            color = '#dc3545'; // locked or broken
                        } else if (door.isOpened) {
                            color = '#198754'; // open
                        }
                    }

                    ctx.fillStyle = color;
                    ctx.strokeStyle = '#ffffff';
                    ctx.lineWidth = 1.5;
                    ctx.fillRect(mx - size / 2, my - size / 2, size, size);
                    ctx.strokeRect(mx - size / 2, my - size / 2, size, size);
                }
            }

            // 2. Draw room nodes
            for (const room of state.rooms) {
                const gridPos = posMap.get(room.index);
                if (!gridPos) continue;
                const pos = inst.worldToScreen(gridPos.x, gridPos.z);
                const rx = pos.x - nodeW / 2;
                const ry = pos.y - nodeH / 2;

                if (rx + nodeW < -20 || rx > w + 20 || ry + nodeH < -20 || ry > h + 20) continue;

                const zStyle = getZoneStyle(room.zone);
                const isSelected = state.selectedRoomIndex === room.index;
                const isHovered = inst.hoveredRoomIndex === room.index;
                const isMatch = search.length > 0 && room.name.toLowerCase().includes(search);
                const dimmed = search.length > 0 && !isMatch;

                ctx.save();
                if (dimmed) ctx.globalAlpha = 0.4;

                const radius = Math.min(6, nodeH * 0.22);
                roundRectPath(ctx, rx, ry, nodeW, nodeH, radius);
                ctx.fillStyle = zStyle.fill;
                ctx.fill();

                ctx.lineWidth = isSelected ? 2.5 : (isMatch ? 2.2 : (isHovered ? 1.8 : 1.1));
                ctx.strokeStyle = isSelected ? '#0d6efd' : (isMatch ? '#fd7e14' : (isHovered ? '#495057' : zStyle.stroke));
                ctx.stroke();

                // Top accent strip
                if (nodeH >= 12) {
                    ctx.save();
                    ctx.clip();
                    ctx.fillStyle = isSelected ? '#0d6efd' : zStyle.accent;
                    ctx.fillRect(rx, ry, nodeW, Math.max(2, Math.min(4, nodeH * 0.14)));
                    ctx.restore();
                }

                // Room label (shown when card is large enough to read cleanly)
                if (options.showRoomNames && nodeW >= 32 && nodeH >= 16) {
                    const fontSize = Math.min(Math.max(Math.floor(nodeH * 0.28), 9), 12);
                    ctx.fillStyle = zStyle.text;
                    ctx.font = `${isSelected ? '600' : '500'} ${fontSize}px system-ui, -apple-system, "Segoe UI", Roboto, sans-serif`;
                    ctx.textAlign = 'center';
                    ctx.textBaseline = 'middle';

                    let label = room.name || `#${room.index}`;
                    const maxTextW = nodeW - 6;
                    if (ctx.measureText(label).width > maxTextW) {
                        while (label.length > 2 && ctx.measureText(label + '…').width > maxTextW) {
                            label = label.slice(0, -1);
                        }
                        label += '…';
                    }
                    ctx.fillText(label, pos.x, pos.y + 1);
                }

                ctx.restore();

                inst.hitRooms.push({ index: room.index, x: rx, y: ry, w: nodeW, h: nodeH });
            }

            // 3. Draw live player markers (when present)
            const players = state.players || [];
            for (const player of players) {
                const isInactive = player.isDead || player.spectateMode !== 0;
                if (options.aliveOnly && isInactive) continue;

                const gp = inst.getPlayerGridPos(player);
                const pos = inst.worldToScreen(gp.x, gp.z);
                if (pos.x < -40 || pos.x > w + 40 || pos.y < -40 || pos.y > h + 40) continue;

                const isSelected = state.selectedPlayerSteamId === player.steamId;
                const isHovered = inst.hoveredPlayerSteamId === player.steamId;
                const isMatch = search.length > 0 &&
                    (player.name.toLowerCase().includes(search) || player.steamId.toLowerCase().includes(search));
                const dimmed = search.length > 0 && !isMatch && !isSelected;

                const r = isSelected ? 8 : 6.5;

                ctx.save();
                if (dimmed) ctx.globalAlpha = 0.4;

                if (isSelected || isMatch) {
                    ctx.beginPath();
                    ctx.arc(pos.x, pos.y, r + 5, 0, Math.PI * 2);
                    ctx.fillStyle = isSelected ? 'rgba(13, 110, 253, 0.22)' : 'rgba(253, 126, 20, 0.25)';
                    ctx.fill();
                }

                if (!isInactive) {
                    const rad = (-player.yaw * Math.PI) / 180;
                    const tipX = pos.x + Math.sin(rad) * (r + 7);
                    const tipY = pos.y - Math.cos(rad) * (r + 7);
                    const leftX = pos.x + Math.sin(rad - 0.55) * (r + 1);
                    const leftY = pos.y - Math.cos(rad - 0.55) * (r + 1);
                    const rightX = pos.x + Math.sin(rad + 0.55) * (r + 1);
                    const rightY = pos.y - Math.cos(rad + 0.55) * (r + 1);

                    ctx.beginPath();
                    ctx.moveTo(tipX, tipY);
                    ctx.lineTo(leftX, leftY);
                    ctx.lineTo(rightX, rightY);
                    ctx.closePath();
                    ctx.fillStyle = isSelected ? '#0d6efd' : '#198754';
                    ctx.fill();
                }

                ctx.beginPath();
                ctx.arc(pos.x, pos.y, r, 0, Math.PI * 2);
                if (isInactive) {
                    ctx.fillStyle = '#ffffff';
                    ctx.fill();
                    ctx.setLineDash([3, 2]);
                    ctx.strokeStyle = isSelected ? '#0d6efd' : '#6c757d';
                    ctx.lineWidth = 2;
                    ctx.stroke();
                    ctx.setLineDash([]);
                } else {
                    ctx.fillStyle = isSelected ? '#0d6efd' : '#198754';
                    ctx.fill();
                    ctx.strokeStyle = '#ffffff';
                    ctx.lineWidth = 2;
                    ctx.stroke();
                }

                if (player.name) {
                    ctx.font = `${isSelected || isHovered ? '600' : '500'} 11px system-ui, -apple-system, "Segoe UI", Roboto, sans-serif`;
                    const textW = ctx.measureText(player.name).width;
                    const pillW = textW + 10;
                    const pillH = 18;
                    const pillX = pos.x - pillW / 2;
                    const pillY = pos.y - r - pillH - 6;

                    roundRectPath(ctx, pillX, pillY, pillW, pillH, 4);
                    ctx.fillStyle = isSelected ? '#0d6efd' : 'rgba(255, 255, 255, 0.94)';
                    ctx.fill();
                    ctx.strokeStyle = isSelected ? '#0d6efd' : (isMatch ? '#fd7e14' : '#ced4da');
                    ctx.lineWidth = 1;
                    ctx.stroke();

                    ctx.fillStyle = isSelected ? '#ffffff' : (isInactive ? '#6c757d' : '#212529');
                    ctx.textAlign = 'center';
                    ctx.textBaseline = 'middle';
                    ctx.fillText(player.name, pos.x, pillY + pillH / 2 + 0.5);
                }

                ctx.restore();

                inst.hitPlayers.push({ steamId: player.steamId, x: pos.x, y: pos.y, r });
            }
        };

        canvas.style.cursor = 'grab';
        canvas.addEventListener('wheel', inst.onWheel, { passive: false });
        canvas.addEventListener('pointerdown', inst.onPointerDown);
        canvas.addEventListener('pointermove', inst.onPointerMove);
        canvas.addEventListener('pointerup', inst.onPointerUp);
        canvas.addEventListener('pointercancel', inst.onPointerUp);

        inst.resizeObserver = new ResizeObserver(() => inst.resize());
        inst.resizeObserver.observe(canvas);
        inst.resize();

        instances.set(canvas, inst);
        return inst;
    }

    window.facilityMap = {
        init(canvas, dotNetRef) {
            if (!canvas) return;
            const existing = instances.get(canvas);
            if (existing) {
                existing.dotNetRef = dotNetRef;
                return;
            }
            createInstance(canvas, dotNetRef);
        },

        update(canvas, state) {
            const inst = instances.get(canvas);
            if (!inst) return;
            const prevCount = inst.state?.rooms?.length || 0;
            inst.state = state;
            const rooms = state?.rooms || [];
            const connections = state?.connections || [];
            const sig = `${state?.mapSeed || ''}|${rooms.length}|${connections.length}`;
            if (rooms.length > 0 && sig !== inst.lastLayoutSignature) {
                inst.layout = organizeLayout(rooms, connections);
                inst.lastLayoutSignature = sig;
                if (!inst.hasFitted || prevCount === 0) {
                    inst.fitToView();
                }
            }
            inst.render();
        },

        zoomBy(canvas, factor) {
            const inst = instances.get(canvas);
            if (!inst) return;
            inst.zoomAround(inst.width / 2, inst.height / 2, factor);
        },

        resetView(canvas) {
            const inst = instances.get(canvas);
            if (!inst) return;
            inst.fitToView();
            inst.render();
        },

        focusRoom(canvas, roomIndex) {
            const inst = instances.get(canvas);
            if (!inst) return;
            const pos = inst.layout.posByRoomIndex.get(roomIndex);
            if (!pos) return;
            inst.offsetX = inst.width / 2 - pos.x * inst.scale;
            inst.offsetY = inst.height / 2 + pos.z * inst.scale;
            inst.render();
        },

        focusPlayer(canvas, steamId) {
            const inst = instances.get(canvas);
            if (!inst || !inst.state?.players) return;
            const player = inst.state.players.find(p => p.steamId === steamId);
            if (!player) return;
            const pos = inst.getPlayerGridPos(player);
            inst.offsetX = inst.width / 2 - pos.x * inst.scale;
            inst.offsetY = inst.height / 2 + pos.z * inst.scale;
            inst.render();
        },

        dispose(canvas) {
            const inst = instances.get(canvas);
            if (!inst) return;
            canvas.removeEventListener('wheel', inst.onWheel);
            canvas.removeEventListener('pointerdown', inst.onPointerDown);
            canvas.removeEventListener('pointermove', inst.onPointerMove);
            canvas.removeEventListener('pointerup', inst.onPointerUp);
            canvas.removeEventListener('pointercancel', inst.onPointerUp);
            if (inst.resizeObserver) inst.resizeObserver.disconnect();
            instances.delete(canvas);
        }
    };
})();
