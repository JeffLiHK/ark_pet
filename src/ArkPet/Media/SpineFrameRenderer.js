window.startRenderer = function startRenderer({ size, fps, animations, maximumBattleFrames }) {
    const spine = window.spine;
    const canvas = document.createElement("canvas");
    canvas.width = canvas.height = size;
    const gl = canvas.getContext("webgl", { alpha: true, antialias: true, preserveDrawingBuffer: true });
    if (!gl) return false;

    const scene = new spine.webgl.SceneRenderer(canvas, gl);
    const models = new Map();
    const bounds = { left: 0, right: 0, top: 0, bottom: 0 };
    const offset = new spine.Vector2();
    const extent = new spine.Vector2();
    const vertices = [];
    let readback;
    let outputPixels;

    function pose(skeleton, animation, index) {
        skeleton.setToSetupPose();
        animation.apply(skeleton, 0, index / fps, false, null, 1, spine.MixBlend.replace, spine.MixDirection.mixIn);
        skeleton.updateWorldTransform();
    }

    function measure(skeleton, animation, count) {
        const area = { left: 0, right: 0, top: 0, bottom: 0 };
        for (let index = 0; index < count; index++) {
            pose(skeleton, animation, index);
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
        gl.clearColor(0, 0, 0, 0);
        gl.clear(gl.COLOR_BUFFER_BIT);
        scene.begin();
        scene.drawSkeleton(skeleton, true);
        scene.end();
    }

    window.renderer = {
        async load({ id, atlas, texture, png, skeletonData, battleAnimations }) {
            if (gl.isContextLost()) return null;
            const bytes = Uint8Array.from(atob(png), char => char.charCodeAt(0));
            // Decode without waiting for a visible document or multiplying the texture's alpha again.
            const image = await createImageBitmap(new Blob([bytes], { type: "image/png" }), { premultiplyAlpha: "none" });
            const maxTextureSize = gl.getParameter(gl.MAX_TEXTURE_SIZE);
            if (gl.isContextLost() || image.width > maxTextureSize || image.height > maxTextureSize) {
                image.close();
                return null;
            }

            const textureAtlas = new spine.TextureAtlas(atlas, file => {
                if (file !== texture) throw new Error(`Unexpected atlas page ${file}`);
                // Ark-Models PNGs already contain premultiplied alpha.
                return new spine.webgl.GLTexture(scene.context, image);
            });
            if (gl.getError() !== gl.NO_ERROR) {
                image.close();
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
            for (const [key, name] of Object.entries(animations)) {
                const animation = data.findAnimation(name);
                if (!animation) {
                    throw new Error(`${id} has no ${name} animation. Found: ${data.animations.map(item => item.name).join(", ")}`);
                }
                clips[key] = animation;
                const count = Math.ceil(animation.duration * fps - 0.0001);
                total += count;
                if (!Number.isFinite(count) || count < 1 || total > 4096) throw new Error(`Invalid duration for ${id}/${name}`);
                counts[key] = count;
                include(modelBounds, measure(skeleton, animation, count));
            }
            for (const key of ["attack", "skill"]) {
                const name = battleAnimations?.[key];
                const animation = name && data.findAnimation(name);
                if (!animation) continue;
                const count = Math.ceil(animation.duration * fps - 0.0001);
                if (!Number.isFinite(count) || count < 1 || count > maximumBattleFrames || total + count > 4096) continue;

                // Preserve the resting composition and omit clips that cannot fit it.
                const clipBounds = measure(skeleton, animation, count);
                if (clipBounds.left < modelBounds.left || clipBounds.right > modelBounds.right ||
                    clipBounds.bottom < modelBounds.bottom || clipBounds.top > modelBounds.top) continue;
                total += count;
                clips[key] = animation;
                counts[key] = count;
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
        preparePixels(outputSize) {
            // Keep the camera established by frame() and change only the output pixel density.
            canvas.width = canvas.height = outputSize;
            gl.viewport(0, 0, outputSize, outputSize);
            readback = new Uint8Array(outputSize * outputSize * 4);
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
            const rgba = new Uint32Array(readback.buffer);
            let destination = 0;
            for (const index of indices) {
                draw(skeleton, clips[clip], index);
                gl.readPixels(0, 0, width, width, gl.RGBA, gl.UNSIGNED_BYTE, readback);
                // WebGL gives bottom-up premultiplied RGBA. WPF expects top-down premultiplied BGRA.
                for (let y = width - 1; y >= 0; y--) {
                    const end = (y + 1) * width;
                    for (let source = y * width; source < end; source++) {
                        const color = rgba[source];
                        pixels[destination++] = (color & 0xff00ff00) | ((color & 0xff) << 16) | ((color >>> 16) & 0xff);
                    }
                }
            }
            return !gl.isContextLost() && gl.getError() === gl.NO_ERROR;
        },
    };
    return true;
};
