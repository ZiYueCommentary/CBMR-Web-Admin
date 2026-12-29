const instances = new WeakMap();

    const ZONE_STYLES = {
        2: { fill: '#d1e7dd', stroke: '#a3cfbb', accent: '#198754', text: '#0f5132' }, // EZ
        1: { fill: '#fff3cd', stroke: '#ffe69c', accent: '#ffc107', text: '#664d03' }, // HCZ
        0: { fill: '#cfe2ff', stroke: '#9ec5fe', accent: '#0d6efd', text: '#084298' }, // LCZ
        default: { fill: '#e9ecef', stroke: '#ced4da', accent: '#6c757d', text: '#495057' }
    };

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

    function computeMetrics(rooms, connections) {
        if (!rooms || rooms.length === 0) {
            return { minX: -10, maxX: 10, minZ: -10, maxZ: 10, spacing: 20 };
        }

        let minX = Infinity, maxX = -Infinity, minZ = Infinity, maxZ = -Infinity;
        const roomByIndex = new Map();
        for (const r of rooms) {
            roomByIndex.set(r.index, r);
            if (r.x < minX) minX = r.x;
            if (r.x > maxX) maxX = r.x;
            if (r.z < minZ) minZ = r.z;
            if (r.z > maxZ) maxZ = r.z;
        }

        // Prefer connected-room distances to determine natural room spacing
        const edgeDistances = [];
        for (const conn of (connections || [])) {
            const a = roomByIndex.get(conn.fromRoomIndex);
            const b = roomByIndex.get(conn.toRoomIndex);
            if (!a || !b) continue;
            const d = Math.hypot(a.x - b.x, a.z - b.z);
            if (d > 0.001) edgeDistances.push(d);
        }

        let spacing = 0;
        if (edgeDistances.length > 0) {
            edgeDistances.sort((a, b) => a - b);
            spacing = edgeDistances[Math.floor(edgeDistances.length / 2)];
        } else {
            const nearest = [];
            for (let i = 0; i < rooms.length; i++) {
                let best = Infinity;
                for (let j = 0; j < rooms.length; j++) {
                    if (i === j) continue;
                    const d = Math.hypot(rooms[i].x - rooms[j].x, rooms[i].z - rooms[j].z);
                    if (d > 0.001 && d < best) best = d;
                }
                if (best < Infinity) nearest.push(best);
            }
            if (nearest.length > 0) {
                nearest.sort((a, b) => a - b);
                spacing = nearest[Math.floor(nearest.length / 2)];
            }
        }

        if (spacing <= 0.001) {
            spacing = Math.max((maxX - minX) / 10, (maxZ - minZ) / 10, 1);
        }

        return { minX, maxX, minZ, maxZ, spacing };
    }

    function createInstance(canvas, dotNetRef) {
        const inst = {
            canvas,
            ctx: canvas.getContext('2d'),
            dotNetRef,
            state: null,
            metrics: { minX: -10, maxX: 10, minZ: -10, maxZ: 10, spacing: 20 },
            lastLayoutSignature: null,
            hasFitted: false,
            scale: 1,
            offsetX: 0,
            offsetY: 0,
            width: 800,
            height: 520,
            dragging: false,
            dragMoved: false,
            pinching: false,
            hadPinch: false,
            activePointers: new Map(),
            lastPinchDistance: 0,
            lastPinchMidX: 0,
            lastPinchMidY: 0,
            pointerStartX: 0,
            pointerStartY: 0,
            lastPointerX: 0,
            lastPointerY: 0,
            hoveredDoorIndex: null,
            hoveredRoomIndex: null,
            hoveredPlayerSteamId: null,
            hitPlayers: [],
            hitRooms: [],
            hitDoors: [],
            resizeObserver: null
        };

        inst.worldToScreen = (wx, wz) => ({
            x: wx * inst.scale + inst.offsetX,
            y: wz * inst.scale + inst.offsetY
        });

        inst.fitToView = () => {
            const rooms = inst.state?.rooms || [];
            if (rooms.length === 0 || inst.width <= 0 || inst.height <= 0) return;

            const m = inst.metrics;
            const padWorld = m.spacing * 0.9;
            const spanX = Math.max(m.maxX - m.minX + padWorld * 2, m.spacing * 2);
            const spanZ = Math.max(m.maxZ - m.minZ + padWorld * 2, m.spacing * 2);
            const margin = 32;
            const availW = Math.max(inst.width - margin * 2, 120);
            const availH = Math.max(inst.height - margin * 2, 120);

            inst.scale = Math.min(availW / spanX, availH / spanZ);
            const centerX = (m.minX + m.maxX) / 2;
            const centerZ = (m.minZ + m.maxZ) / 2;
            inst.offsetX = inst.width / 2 - centerX * inst.scale;
            inst.offsetY = inst.height / 2 - centerZ * inst.scale;
            inst.hasFitted = true;
        };

        inst.resize = () => {
            const rect = canvas.getBoundingClientRect();
            if (rect.width <= 0 || rect.height <= 0) return;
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
            const spacing = inst.metrics.spacing > 0 ? inst.metrics.spacing : 1;
            const minScale = Math.max(0.01, 4 / spacing);
            const maxScale = Math.max(minScale, 480 / spacing);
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
            let closestDoor = null;
            let closestDistance = Infinity;
            for (const door of inst.hitDoors) {
                const distance = Math.hypot(sx - door.x, sy - door.y);
                if (distance <= door.radius && distance < closestDistance) {
                    closestDoor = door.index;
                    closestDistance = distance;
                }
            }
            return closestDoor === null ? null : { kind: 'door', id: String(closestDoor) };
        };

        inst.onWheel = (e) => {
            if (e.deltaY === 0) return;
            e.preventDefault();
            const rect = canvas.getBoundingClientRect();
            const sx = e.clientX - rect.left;
            const sy = e.clientY - rect.top;
            const factor = e.deltaY < 0 ? 1.15 : 1 / 1.15;
            inst.zoomAround(sx, sy, factor);
        };

        inst.getPinchMetrics = () => {
            const pts = Array.from(inst.activePointers.values());
            if (pts.length < 2) return null;
            const [p1, p2] = pts;
            return {
                midX: (p1.x + p2.x) / 2,
                midY: (p1.y + p2.y) / 2,
                distance: Math.hypot(p2.x - p1.x, p2.y - p1.y)
            };
        };

        inst.onGesture = (e) => {
            e.preventDefault();
        };

        inst.onPointerDown = (e) => {
            if (e.pointerType === 'mouse' && e.button !== 0) return;
            inst.activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
            try { canvas.setPointerCapture(e.pointerId); } catch { }

            if (inst.activePointers.size === 1) {
                inst.dragging = true;
                inst.dragMoved = false;
                inst.pinching = false;
                inst.hadPinch = false;
                inst.pointerStartX = e.clientX;
                inst.pointerStartY = e.clientY;
                inst.lastPointerX = e.clientX;
                inst.lastPointerY = e.clientY;
                canvas.style.cursor = 'grabbing';
            } else if (inst.activePointers.size >= 2) {
                const pinch = inst.getPinchMetrics();
                inst.dragging = false;
                inst.pinching = true;
                inst.hadPinch = true;
                inst.dragMoved = true;
                if (pinch) {
                    inst.lastPinchDistance = pinch.distance;
                    inst.lastPinchMidX = pinch.midX;
                    inst.lastPinchMidY = pinch.midY;
                }
            }
        };

        inst.onPointerMove = (e) => {
            const rect = canvas.getBoundingClientRect();

            if (inst.activePointers.has(e.pointerId)) {
                inst.activePointers.set(e.pointerId, { x: e.clientX, y: e.clientY });

                if (inst.activePointers.size >= 2) {
                    const pinch = inst.getPinchMetrics();
                    if (pinch) {
                        if (inst.pinching && inst.lastPinchDistance > 0 && pinch.distance > 0) {
                            inst.offsetX += pinch.midX - inst.lastPinchMidX;
                            inst.offsetY += pinch.midY - inst.lastPinchMidY;
                            const sx = pinch.midX - rect.left;
                            const sy = pinch.midY - rect.top;
                            inst.zoomAround(sx, sy, pinch.distance / inst.lastPinchDistance);
                        }
                        inst.pinching = true;
                        inst.lastPinchDistance = pinch.distance;
                        inst.lastPinchMidX = pinch.midX;
                        inst.lastPinchMidY = pinch.midY;
                    }
                    return;
                }

                if (inst.dragging) {
                    const dx = e.clientX - inst.lastPointerX;
                    const dy = e.clientY - inst.lastPointerY;
                    const moveThreshold = e.pointerType === 'touch' ? 6 : 2;
                    if (Math.hypot(e.clientX - inst.pointerStartX, e.clientY - inst.pointerStartY) > moveThreshold) {
                        inst.dragMoved = true;
                    }
                    inst.offsetX += dx;
                    inst.offsetY += dy;
                    inst.lastPointerX = e.clientX;
                    inst.lastPointerY = e.clientY;
                    inst.render();
                    return;
                }
            }

            if (e.pointerType === 'touch') return;

            const sx = e.clientX - rect.left;
            const sy = e.clientY - rect.top;
            const hit = inst.hitTest(sx, sy);
            const nextHoverPlayer = hit?.kind === 'player' ? hit.id : null;
            const nextHoverRoom = hit?.kind === 'room' ? Number(hit.id) : null;
            const nextHoverDoor = hit?.kind === 'door' ? Number(hit.id) : null;
            canvas.style.cursor = hit ? 'pointer' : 'grab';
            if (nextHoverPlayer !== inst.hoveredPlayerSteamId || nextHoverRoom !== inst.hoveredRoomIndex ||
                nextHoverDoor !== inst.hoveredDoorIndex) {
                inst.hoveredPlayerSteamId = nextHoverPlayer;
                inst.hoveredRoomIndex = nextHoverRoom;
                inst.hoveredDoorIndex = nextHoverDoor;
                inst.render();
            }
        };

        inst.onPointerUp = (e) => {
            if (!inst.activePointers.has(e.pointerId)) return;
            inst.activePointers.delete(e.pointerId);
            try { canvas.releasePointerCapture(e.pointerId); } catch { }

            if (inst.activePointers.size >= 2) {
                const pinch = inst.getPinchMetrics();
                if (pinch) {
                    inst.lastPinchDistance = pinch.distance;
                    inst.lastPinchMidX = pinch.midX;
                    inst.lastPinchMidY = pinch.midY;
                }
                return;
            }

            if (inst.activePointers.size === 1) {
                const [remaining] = inst.activePointers.values();
                inst.pinching = false;
                inst.dragging = true;
                inst.dragMoved = true;
                inst.lastPointerX = remaining.x;
                inst.lastPointerY = remaining.y;
                return;
            }

            const shouldSelect = e.type === 'pointerup' && !inst.dragMoved && !inst.hadPinch && inst.dotNetRef;
            inst.dragging = false;
            inst.pinching = false;
            inst.hadPinch = false;
            inst.lastPinchDistance = 0;

            const rect = canvas.getBoundingClientRect();
            const sx = e.clientX - rect.left;
            const sy = e.clientY - rect.top;
            const hit = inst.hitTest(sx, sy);
            canvas.style.cursor = hit ? 'pointer' : 'grab';

            if (shouldSelect) {
                if (hit) {
                    inst.dotNetRef.invokeMethodAsync('OnMapSelectionChanged', hit.kind, hit.id).catch(() => {});
                } else {
                    inst.dotNetRef.invokeMethodAsync('OnMapSelectionChanged', 'none', '').catch(() => {});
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
            inst.hitDoors = [];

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
            const roomByIndex = new Map();
            for (const r of state.rooms) {
                roomByIndex.set(r.index, r);
            }

            const doorByIndex = new Map();
            for (const d of (state.doors || [])) {
                doorByIndex.set(d.index, d);
            }

            // Room node size strictly proportional to real world spacing (no hard minimum floor that causes overlap)
            const spacingPx = inst.metrics.spacing * inst.scale;
            const nodeW = Math.min(Math.max(spacingPx * 0.72, 4), 150);
            const nodeH = Math.min(Math.max(spacingPx * 0.50, 4), 76);

            // 1. Draw connectivity edges & door markers
            for (const conn of (state.connections || [])) {
                const from = roomByIndex.get(conn.fromRoomIndex);
                const to = roomByIndex.get(conn.toRoomIndex);
                if (!from || !to) continue;

                const p1 = inst.worldToScreen(from.x, from.z);
                const p2 = inst.worldToScreen(to.x, to.z);

                const isHighlighted =
                    state.selectedRoomIndex === from.index ||
                    state.selectedRoomIndex === to.index ||
                    (options.showDoors && conn.doorIndex != null && state.selectedDoorIndex === conn.doorIndex);

                ctx.strokeStyle = isHighlighted ? '#0d6efd' : '#8d99a6';
                ctx.lineWidth = isHighlighted ? Math.max(1.8, Math.min(3.5, spacingPx * 0.06)) : Math.max(1, Math.min(2.2, spacingPx * 0.04));
                ctx.beginPath();
                ctx.moveTo(p1.x, p1.y);
                ctx.lineTo(p2.x, p2.y);
                ctx.stroke();

                if (options.showDoors && conn.doorIndex != null) {
                    const door = doorByIndex.get(conn.doorIndex);
                    const mx = (p1.x + p2.x) / 2;
                    const my = (p1.y + p2.y) / 2;
                    const size = Math.min(Math.max(spacingPx * 0.16, 7), 13);

                    let color = '#6c757d'; // closed
                    if (door) {
                        inst.hitDoors.push({ index: door.index, x: mx, y: my, radius: Math.max(10, size / 2 + 4) });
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
                    if (state.selectedDoorIndex === conn.doorIndex || inst.hoveredDoorIndex === conn.doorIndex) {
                        ctx.strokeStyle = '#0d6efd';
                        ctx.lineWidth = 2;
                        ctx.strokeRect(mx - size / 2 - 2, my - size / 2 - 2, size + 4, size + 4);
                    }
                }
            }

            // 2. Draw room nodes directly at their real world (x, z) coordinates
            for (const room of state.rooms) {
                const pos = inst.worldToScreen(room.x, room.z);
                const rx = pos.x - nodeW / 2;
                const ry = pos.y - nodeH / 2;

                if (rx + nodeW < -20 || rx > w + 20 || ry + nodeH < -20 || ry > h + 20) continue;

                const zStyle = getZoneStyle(room.zone);
                const isSelected = state.selectedRoomIndex === room.index;
                const isHovered = inst.hoveredRoomIndex === room.index;
                const isMatch = search.length > 0 && (room.name || '').toLowerCase().includes(search);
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

                if (nodeH >= 12) {
                    ctx.save();
                    ctx.clip();
                    ctx.fillStyle = isSelected ? '#0d6efd' : zStyle.accent;
                    ctx.fillRect(rx, ry, nodeW, Math.max(2, Math.min(4, nodeH * 0.14)));
                    ctx.restore();
                }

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

                const pos = inst.worldToScreen(player.x, player.z);
                if (pos.x < -40 || pos.x > w + 40 || pos.y < -40 || pos.y > h + 40) continue;

                const isSelected = state.selectedPlayerSteamId === player.steamId;
                const isHovered = inst.hoveredPlayerSteamId === player.steamId;
                const isMatch = search.length > 0 &&
                    ((player.name || '').toLowerCase().includes(search) || (player.steamId || '').toLowerCase().includes(search));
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
                    const tipY = pos.y + Math.cos(rad) * (r + 7);
                    const leftX = pos.x + Math.sin(rad - 0.55) * (r + 1);
                    const leftY = pos.y + Math.cos(rad - 0.55) * (r + 1);
                    const rightX = pos.x + Math.sin(rad + 0.55) * (r + 1);
                    const rightY = pos.y + Math.cos(rad + 0.55) * (r + 1);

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
        canvas.addEventListener('gesturestart', inst.onGesture, { passive: false });
        canvas.addEventListener('gesturechange', inst.onGesture, { passive: false });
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

    export function init(canvas, dotNetRef) {
        if (!canvas) return;
        const existing = instances.get(canvas);
        if (existing) {
            existing.dotNetRef = dotNetRef;
            return;
        }
        createInstance(canvas, dotNetRef);
    }

    export function updateLayout(canvas, layout) {
        const inst = instances.get(canvas);
        if (!inst) return;
        const prevCount = inst.layout?.rooms?.length || 0;
        const rooms = layout?.rooms || [];
        const connections = layout?.connections || [];
        inst.layout = {
            mapSeed: layout?.mapSeed || '',
            rooms,
            connections
        };
        const sig = `${inst.layout.mapSeed}|${rooms.length}|${connections.length}`;
        if (rooms.length > 0 && sig !== inst.lastLayoutSignature) {
            inst.metrics = computeMetrics(rooms, connections);
            inst.lastLayoutSignature = sig;
            if (!inst.hasFitted || prevCount === 0) {
                inst.fitToView();
            }
        } else if (rooms.length === 0) {
            inst.lastLayoutSignature = '';
        }
        if (inst.state) {
            inst.state.mapSeed = inst.layout.mapSeed;
            inst.state.rooms = rooms;
            inst.state.connections = connections;
            inst.render();
        }
    }

    export function updateSnapshot(canvas, snapshot) {
        const inst = instances.get(canvas);
        if (!inst) return;
        const layout = inst.layout || { mapSeed: '', rooms: [], connections: [] };
        inst.state = {
            mapSeed: layout.mapSeed,
            rooms: layout.rooms,
            connections: layout.connections,
            players: snapshot?.players || [],
            doors: snapshot?.doors || [],
            options: snapshot?.options || {},
            selectedPlayerSteamId: snapshot?.selectedPlayerSteamId ?? null,
            selectedRoomIndex: snapshot?.selectedRoomIndex ?? null,
            selectedDoorIndex: snapshot?.selectedDoorIndex ?? null,
            emptyText: snapshot?.emptyText || ''
        };
        inst.render();
    }

    export function update(canvas, state) {
        updateLayout(canvas, state);
        updateSnapshot(canvas, state);
    }

    export function zoomBy(canvas, factor) {
        const inst = instances.get(canvas);
        if (!inst) return;
        inst.zoomAround(inst.width / 2, inst.height / 2, factor);
    }

    export function resetView(canvas) {
        const inst = instances.get(canvas);
        if (!inst) return;
        inst.fitToView();
        inst.render();
    }

    export function focusRoom(canvas, roomIndex) {
        const inst = instances.get(canvas);
        if (!inst || !inst.state?.rooms) return;
        const room = inst.state.rooms.find(r => r.index === roomIndex);
        if (!room) return;
        inst.offsetX = inst.width / 2 - room.x * inst.scale;
        inst.offsetY = inst.height / 2 - room.z * inst.scale;
        inst.render();
    }

    export function focusPlayer(canvas, steamId) {
        const inst = instances.get(canvas);
        if (!inst || !inst.state?.players) return;
        const player = inst.state.players.find(p => p.steamId === steamId);
        if (!player) return;
        inst.offsetX = inst.width / 2 - player.x * inst.scale;
        inst.offsetY = inst.height / 2 - player.z * inst.scale;
        inst.render();
    }

    export function dispose(canvas) {
        const inst = instances.get(canvas);
        if (!inst) return;
        canvas.removeEventListener('wheel', inst.onWheel);
        canvas.removeEventListener('gesturestart', inst.onGesture);
        canvas.removeEventListener('gesturechange', inst.onGesture);
        canvas.removeEventListener('pointerdown', inst.onPointerDown);
        canvas.removeEventListener('pointermove', inst.onPointerMove);
        canvas.removeEventListener('pointerup', inst.onPointerUp);
        canvas.removeEventListener('pointercancel', inst.onPointerUp);
        if (inst.resizeObserver) inst.resizeObserver.disconnect();
        instances.delete(canvas);
    }
