function addAtlasRegionLookup(atlas) {
    const regions = new Map(atlas.regions.map(region => [region.name, region]));
    const encoder = new TextEncoder();
    for (const region of atlas.regions) {
        if (/[^\x00-\x7f]/.test(region.name)) {
            // Spine 3.8 interprets non-ASCII bytes in binary names as signed characters.
            const binaryName = Array.from(encoder.encode(region.name),
                byte => String.fromCharCode(byte > 127 ? byte - 256 : byte)).join("");
            if (!regions.has(binaryName)) regions.set(binaryName, region);
        }
    }
    atlas.findRegion = name => regions.get(name.trim()) ?? null;
}

function findEnemyAnimation(data, ...names) {
    for (const name of names) {
        const exact = data.animations.find(animation => animation.name.toLowerCase() === name);
        if (exact) return exact;
        const variant = new RegExp(`(^|_)${name}\\d*(_|$)`, "i");
        const candidates = data.animations.filter(animation => variant.test(animation.name) &&
            !/(^|_)(begin|start|end|exit|out)(_|$)/i.test(animation.name));
        const match = candidates.find(animation => /(^|_)loop(_|$)/i.test(animation.name)) ?? candidates[0];
        if (match) return match;
    }
    return null;
}

window.startRenderer = function startRenderer({ size, fps, animations, maximumBattleFrames, pixelReadback }) {
    const spine = window.spine;
    const options = { alpha: true, antialias: true, preserveDrawingBuffer: !pixelReadback };

    function createRenderer(contextType) {
        const canvas = document.createElement("canvas");
        canvas.width = canvas.height = size;
        const gl = canvas.getContext(contextType, options);
        return gl && { canvas, gl, scene: new spine.webgl.SceneRenderer(canvas, gl) };
    }

    let bufferedRenderer;
    if (pixelReadback) {
        try {
            bufferedRenderer = createRenderer("webgl2");
        } catch (error) {
            console.warn("Spine WebGL2 initialization failed.", error);
        }
    }
    const renderer = bufferedRenderer ?? createRenderer("webgl");
    if (!renderer) return false;

    const { canvas, gl, scene } = renderer;
    const gl2 = bufferedRenderer?.gl;
    const models = new Map();
    const bounds = { left: 0, right: 0, top: 0, bottom: 0 };
    const offset = new spine.Vector2();
    const extent = new spine.Vector2();
    const vertices = [];
    let readback;
    let pixelPackBuffer;
    let outputPixels;
    gl.clearColor(0, 0, 0, 0);

    function pose(skeleton, animation, index) {
        skeleton.setToSetupPose();
        animation.apply(skeleton, 0, index / fps, false, null, 1, spine.MixBlend.replace, spine.MixDirection.mixIn);
        skeleton.updateWorldTransform();
    }

    function measure(skeleton, animation, count, requireVisible = false) {
        const area = { left: 0, right: 0, top: 0, bottom: 0 };
        for (let index = 0; index < count; index++) {
            pose(skeleton, animation, index);
            if (requireVisible && !skeleton.drawOrder.some(slot => {
                const attachment = slot.getAttachment();
                return slot.bone.active && slot.color.a > 0 &&
                    (attachment instanceof spine.RegionAttachment || attachment instanceof spine.MeshAttachment) &&
                    attachment.color.a > 0;
            })) continue;
            skeleton.getBounds(offset, extent, vertices);
            if (!Number.isFinite(offset.x + offset.y + extent.x + extent.y)) continue;
            area.left = Math.min(area.left, offset.x);
            area.right = Math.max(area.right, offset.x + extent.x);
            area.bottom = Math.min(area.bottom, offset.y);
            area.top = Math.max(area.top, offset.y + extent.y);
        }
        return area;
    }

    function include(area, other) {
        area.left = Math.min(area.left, other.left);
        area.right = Math.max(area.right, other.right);
        area.bottom = Math.min(area.bottom, other.bottom);
        area.top = Math.max(area.top, other.top);
    }

    function draw(skeleton, animation, index) {
        pose(skeleton, animation, index);
        gl.clear(gl.COLOR_BUFFER_BIT);
        scene.begin();
        scene.drawSkeleton(skeleton, true);
        scene.end();
    }

    function copyPixels(source, destination, width, start, offset) {
        // WebGL gives bottom-up premultiplied RGBA. WPF expects top-down premultiplied BGRA.
        for (let y = width - 1; y >= 0; y--) {
            const end = start + (y + 1) * width;
            for (let index = end - width; index < end; index++) {
                const color = source[index];
                destination[offset++] = (color & 0xff00ff00) | ((color & 0xff) << 16) | ((color >>> 16) & 0xff);
            }
        }
    }

    function drawToPixelBuffer(skeleton, animation, indices, width, frameBytes) {
        gl2.bindBuffer(gl2.PIXEL_PACK_BUFFER, pixelPackBuffer);
        try {
            for (let slot = 0; slot < indices.length; slot++) {
                draw(skeleton, animation, indices[slot]);
                gl2.readPixels(0, 0, width, width, gl2.RGBA, gl2.UNSIGNED_BYTE, slot * frameBytes);
            }
            // Retrieve the whole batch with a single GPU synchronization.
            gl2.getBufferSubData(gl2.PIXEL_PACK_BUFFER, 0, readback, 0, indices.length * frameBytes);
            return !gl2.isContextLost() && gl2.getError() === gl2.NO_ERROR;
        } finally {
            gl2.bindBuffer(gl2.PIXEL_PACK_BUFFER, null);
        }
    }

    window.renderer = {
        async load({ id, atlas, textures, skeletonData, battleAnimations, isEnemy }) {
            if (gl.isContextLost()) return null;
            const maxTextureSize = gl.getParameter(gl.MAX_TEXTURE_SIZE);
            const images = new Map();
            for (const [file, png] of Object.entries(textures)) {
                const bytes = Uint8Array.from(atob(png), char => char.charCodeAt(0));
                // Ark-Models PNGs already contain premultiplied alpha.
                const image = await createImageBitmap(new Blob([bytes], { type: "image/png" }), { premultiplyAlpha: "none" });
                images.set(file, image);
                if (gl.isContextLost() || image.width > maxTextureSize || image.height > maxTextureSize) {
                    for (const bitmap of images.values()) bitmap.close();
                    return null;
                }
            }

            const textureAtlas = new spine.TextureAtlas(atlas, file => {
                const image = images.get(file);
                if (!image) throw new Error(`Unexpected atlas page ${file}`);
                return new spine.webgl.GLTexture(scene.context, image);
            });
            addAtlasRegionLookup(textureAtlas);
            if (gl.getError() !== gl.NO_ERROR) {
                for (const bitmap of images.values()) bitmap.close();
                return null;
            }

            const attachmentLoader = new spine.AtlasAttachmentLoader(textureAtlas);
            const skeletonBytes = Uint8Array.from(atob(skeletonData), char => char.charCodeAt(0));
            // Some source packs use the .skel filename for Spine JSON exports.
            const prefix = new TextDecoder().decode(skeletonBytes.subarray(0, 64));
            const data = /^\s*\{\s*"/.test(prefix)
                ? new spine.SkeletonJson(attachmentLoader).readSkeletonData(new TextDecoder().decode(skeletonBytes))
                : new spine.SkeletonBinary(attachmentLoader).readSkeletonData(skeletonBytes);
            const skeleton = new spine.Skeleton(data);
            const clips = {};
            const counts = {};
            const modelBounds = { left: 0, right: 0, top: 0, bottom: 0 };
            let total = 0;
            function addClip(key, animation, count, clipBounds) {
                clips[key] = animation;
                counts[key] = count;
                total += count;
                include(modelBounds, clipBounds);
            }

            if (isEnemy) {
                const setup = new spine.Animation("Setup pose", [], 0);
                const standing = [
                    findEnemyAnimation(data, "idle", "idile", "stand", "relax"),
                    findEnemyAnimation(data, "default"),
                    setup
                ];
                const normalSkin = data.skins.find(skin => skin.name.toLowerCase() === "normal");
                const skins = new Set([null, normalSkin ?? null, ...data.skins.filter(skin => skin !== data.defaultSkin)]);
                // A few enemies have no visible attachments until a named skin is selected.
                restingPose:
                for (const candidates of [standing, data.animations]) {
                    for (const skin of skins) {
                        skeleton.setSkin(skin);
                        for (const animation of new Set(candidates)) {
                            if (!animation) continue;
                            const count = Math.max(1, Math.ceil(animation.duration * fps - 0.0001));
                            if (!Number.isFinite(count) || count > 4096) continue;
                            const area = measure(skeleton, animation, count, true);
                            if (area.right <= area.left || area.top <= area.bottom) continue;
                            addClip("idle", animation, count, area);
                            break restingPose;
                        }
                    }
                }
                if (!clips.idle) throw new Error(`${id} has no visible resting pose.`);
            }

            const restingAnimations = isEnemy ? {
                move: findEnemyAnimation(data, "move", "walk", "run"),
                sit: findEnemyAnimation(data, "sit"),
                sleep: findEnemyAnimation(data, "sleep"),
                touch: findEnemyAnimation(data, "interact")
            } : Object.fromEntries(Object.entries(animations).map(([key, name]) => [key, data.findAnimation(name)]));

            for (const [key, animation] of Object.entries(restingAnimations)) {
                if (!animation) {
                    if (key === "idle") {
                        throw new Error(`${id} has no ${animations.idle} animation. Found: ${data.animations.map(item => item.name).join(", ")}`);
                    }
                    continue;
                }
                const count = Math.ceil(animation.duration * fps - 0.0001);
                if (!Number.isFinite(count) || count < 1 || total + count > 4096) {
                    if (isEnemy) continue;
                    throw new Error(`Invalid duration for ${id}/${animation.name}`);
                }
                addClip(key, animation, count, measure(skeleton, animation, count));
            }
            for (const key of ["attack", "skill"]) {
                const name = battleAnimations?.[key];
                const animation = name ? data.findAnimation(name) : isEnemy ? findEnemyAnimation(data, key) : null;
                if (!animation) continue;
                const count = Math.ceil(animation.duration * fps - 0.0001);
                if (!Number.isFinite(count) || count < 1 || count > maximumBattleFrames || total + count > 4096) continue;

                // Preserve the resting composition and omit clips that cannot fit it.
                const clipBounds = measure(skeleton, animation, count);
                if (clipBounds.left < modelBounds.left || clipBounds.right > modelBounds.right ||
                    clipBounds.bottom < modelBounds.bottom || clipBounds.top > modelBounds.top) continue;
                addClip(key, animation, count, clipBounds);
            }
            if (isEnemy && !clips.touch) {
                // Use the interaction frame budget so longer attacks can play in full.
                const name = battleAnimations?.attack;
                const attack = name ? data.findAnimation(name) : findEnemyAnimation(data, "attack");
                if (attack) {
                    const count = Math.ceil(attack.duration * fps - 0.0001);
                    if (Number.isFinite(count) && count >= 1 && total + count <= 4096) {
                        addClip("touch", attack, count, measure(skeleton, attack, count));
                    }
                }
            }
            include(bounds, modelBounds);
            models.set(id, { skeleton, clips });
            return gl.isContextLost() ? null : counts;
        },
        frame() {
            if (gl.isContextLost()) return null;
            // Give every animation and outfit the same camera and model origin.
            const padding = 12;
            const unitsPerPixel = Math.max(bounds.right - bounds.left, bounds.top - bounds.bottom) / (size - padding * 2);
            if (!(unitsPerPixel > 0)) throw new Error("No visible skeleton bounds were found.");
            const x = (bounds.left + bounds.right) / 2;
            const y = (bounds.top + bounds.bottom) / 2;
            scene.camera.position.set(x, y, 0);
            scene.camera.setViewport(size * unitsPerPixel, size * unitsPerPixel);
            gl.viewport(0, 0, size, size);
            return {
                width: size, height: size,
                anchorX: Math.round(size / 2 - x / unitsPerPixel),
                anchorY: Math.round(size / 2 + y / unitsPerPixel),
            };
        },
        render({ id, clip, start, end }) {
            if (gl.isContextLost()) return null;
            const { skeleton, clips } = models.get(id);
            const frames = [];
            for (let index = start; index < end; index++) {
                draw(skeleton, clips[clip], index);
                frames.push(canvas.toDataURL("image/png").split(",", 2)[1]);
            }
            return gl.isContextLost() || gl.getError() !== gl.NO_ERROR ? null : frames;
        },
        preparePixels(outputSize, batchSize) {
            // Keep the camera established by frame() and change only the output pixel density.
            canvas.width = canvas.height = outputSize;
            gl.viewport(0, 0, outputSize, outputSize);
            const frameBytes = outputSize * outputSize * 4;
            if (gl2) {
                pixelPackBuffer = gl2.createBuffer();
                if (pixelPackBuffer) {
                    gl2.bindBuffer(gl2.PIXEL_PACK_BUFFER, pixelPackBuffer);
                    gl2.bufferData(gl2.PIXEL_PACK_BUFFER, frameBytes * batchSize, gl2.STREAM_READ);
                    gl2.bindBuffer(gl2.PIXEL_PACK_BUFFER, null);
                    if (gl2.getError() !== gl2.NO_ERROR) {
                        gl2.deleteBuffer(pixelPackBuffer);
                        pixelPackBuffer = null;
                    }
                }
            }
            readback = new Uint8Array(pixelPackBuffer ? frameBytes * batchSize : frameBytes);
            outputPixels = new Promise(resolve => {
                window.chrome.webview.addEventListener("sharedbufferreceived", event => {
                    resolve(new Uint32Array(event.getBuffer()));
                }, { once: true });
            });
            return true;
        },
        async renderPixels({ id, clip, indices }) {
            const pixels = await outputPixels;
            const width = canvas.width;
            const area = width * width;
            if (gl.isContextLost() || indices.length * area > pixels.length) return false;
            const { skeleton, clips } = models.get(id);
            const animation = clips[clip];
            const frameBytes = area * 4;
            if (pixelPackBuffer) {
                if (drawToPixelBuffer(skeleton, animation, indices, width, frameBytes)) {
                    const rgba = new Uint32Array(readback.buffer);
                    for (let slot = 0; slot < indices.length; slot++) {
                        copyPixels(rgba, pixels, width, slot * area, slot * area);
                    }
                    return true;
                }
                if (gl2.isContextLost()) return false;
                gl2.deleteBuffer(pixelPackBuffer);
                pixelPackBuffer = null;
                readback = new Uint8Array(frameBytes);
            }
            const rgba = new Uint32Array(readback.buffer);
            for (let slot = 0; slot < indices.length; slot++) {
                draw(skeleton, animation, indices[slot]);
                gl.readPixels(0, 0, width, width, gl.RGBA, gl.UNSIGNED_BYTE, readback);
                copyPixels(rgba, pixels, width, 0, slot * area);
            }
            return !gl.isContextLost() && gl.getError() === gl.NO_ERROR;
        },
    };
    return true;
};
