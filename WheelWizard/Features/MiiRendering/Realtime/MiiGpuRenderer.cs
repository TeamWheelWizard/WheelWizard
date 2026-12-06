using System.Numerics;
using MiiAnim.Core.Evaluation;
using MiiAnim.Core.Rig;
using Silk.NET.OpenGL;
using WheelWizard.MiiRendering.Configuration;
using WheelWizard.MiiRendering.FaceLibrary;
using WheelWizard.MiiRendering.Services;

namespace WheelWizard.MiiRendering.Realtime;

/// <summary>One frame for <see cref="MiiGpuRenderer"/>: a posed Mii plus how the CPU renderer would frame it.</summary>
public sealed record MiiGpuFrame(MiiRealtimeFrameSetup Setup, MiiPose Pose, IReadOnlyList<HeadMeshData>? Head, string? HeadKey)
{
    /// <summary>Particles in stage space (see <see cref="MiiAnim.Core.Evaluation.MiiStage"/>), drawn over the Mii.</summary>
    public IReadOnlyList<Particle> Particles { get; init; } = [];

    /// <summary>
    /// When set, the head is drawn as these passes instead of just <see cref="Head"/> (e.g. a part sliding out while
    /// its replacement slides in, or a highlighted part).
    /// </summary>
    public IReadOnlyList<HeadPass>? HeadPasses { get; init; }

    /// <summary>Body parts drawn lighter (bit per <see cref="MiiBone"/>), e.g. under the cursor.</summary>
    public int BodyHoverMask { get; init; }

    /// <summary>Fades the whole Mii.</summary>
    public float Alpha { get; init; } = 1f;

    /// <summary>Draws the Mii locked (see <see cref="MiiImages.Domain.LockedMii"/>): grey, with scan lines moving over it.</summary>
    public LockedLook? Locked { get; init; }
}

/// <param name="Seconds">How far the scan lines have moved along.</param>
/// <param name="LinePitch">Pixels from one scan line to the next.</param>
public readonly record struct LockedLook(float Seconds, float LinePitch);

/// <summary>Draws (some of) the meshes of a head, optionally moved, faded, tinted or with another mask texture.</summary>
public sealed record HeadPass(string HeadKey, IReadOnlyList<HeadMeshData> Head)
{
    /// <summary>Which shapes to draw; null draws all of them.</summary>
    public Func<HeadShape, bool>? Shapes { get; init; }

    /// <summary>Replaces the texture of the mask mesh (see <see cref="NativeMiiRenderer.BuildMaskLayer"/>).</summary>
    public MaskLayerPass? Mask { get; init; }

    /// <summary>Moves the meshes, in head model units.</summary>
    public Vector3 Offset { get; init; }

    /// <summary>Shifts the mask texture (texture coordinates): positive X moves its content to the left.</summary>
    public Vector2 MaskUvOffset { get; init; }

    /// <summary>Only draws the mask where it samples inside this area (min x, min y, max x, max y): e.g. one eye.</summary>
    public Vector4? MaskUvClip { get; init; }

    public float Alpha { get; init; } = 1f;

    /// <summary>Drawn after every other pass, faded ones included (e.g. the nose's outline over a sliding face part).</summary>
    public bool OnTop { get; init; }

    /// <summary>Colour (rgb) and amount (a) to tint the shapes picked by <see cref="TintShapes"/> (all when null).</summary>
    public Vector4 Tint { get; init; }

    public Func<HeadShape, bool>? TintShapes { get; init; }
}

/// <summary>A mask texture to upload once and keep under <see cref="Key"/>.</summary>
public sealed record MaskLayerPass(string Key, MiiMaskLayerTexture Texture);

/// <summary>
/// OpenGL renderer for one Mii (skinned body + head) with the same shading as the CPU renderer.
/// Clears to transparent so it can sit on top of any UI. All calls must happen on the GL thread.
/// </summary>
internal sealed unsafe class MiiGpuRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly uint _headProgram;
    private readonly uint _bodyProgram;
    private readonly Dictionary<string, GpuMesh[]> _heads = new();
    private readonly Dictionary<MiiBodyModel, GpuMesh[]> _bodies = new();
    private readonly Dictionary<string, uint> _maskLayers = new();
    private readonly LinkedList<string> _maskLayerOrder = new();
    private const int MaxMaskLayers = 24;
    private static readonly Vector4 NoClip = new(-1e9f, -1e9f, 1e9f, 1e9f);
    private readonly ParticleRenderer? _particles;

    /// <summary>Uniform locations never change after linking; asking the driver every draw adds up with many Miis.</summary>
    private readonly Dictionary<(uint Program, string Name), int> _uniforms = new();

    // Offscreen layer for fading 3D things (see DrawFaded).
    private readonly uint _compositeProgram;
    private readonly uint _emptyVao;
    private uint _layerFbo;
    private uint _layerTexture;
    private uint _layerDepth;
    private (int Width, int Height) _layerSize;
    private bool _layerBroken;

    // Multisampled frame: everything is drawn into it for smooth mesh edges, then it's resolved and laid over the target.
    private const int MaxSamples = 4;
    private uint _msaaFbo;
    private uint _msaaColor;
    private uint _msaaDepth;
    private uint _resolveFbo;
    private uint _resolveTexture;
    private (int Width, int Height) _msaaSize;
    private bool _msaaBroken;

    /// <summary>Height of the frame being drawn, in pixels.</summary>
    private int _height;

    private sealed record GpuMesh(uint Vao, uint Vbo, uint Ebo, int IndexCount, uint Texture, HeadMeshData? Head, bool IsPants);

    public MiiGpuRenderer(GL gl, bool isEs)
    {
        _gl = gl;
        var header = MiiShaders.Header(isEs);
        _headProgram = CreateProgram(header + MiiShaders.HeadVertex, header + MiiShaders.HeadFragment);
        _bodyProgram = CreateProgram(header + MiiShaders.BodyVertex, header + MiiShaders.BodyFragment);
        _compositeProgram = CreateProgram(header + MiiShaders.CompositeVertex, header + MiiShaders.CompositeFragment);
        _emptyVao = _gl.GenVertexArray();
        try
        {
            _particles = new ParticleRenderer(gl, header);
        }
        catch (InvalidOperationException)
        {
            // Particles are an extra: still draw the Mii when their shader doesn't compile on this driver.
            _particles = null;
        }
    }

    public void Render(MiiGpuFrame? frame, int width, int height)
    {
        _height = height;
        _gl.Viewport(0, 0, (uint)width, (uint)height);
        _gl.ClearColor(0f, 0f, 0f, 0f);
        _gl.ClearDepth(1f);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        if (frame is null)
            return;
        // Where the frame goes (the UI's framebuffer). It's drawn into the multisampled one when the driver can.
        var output = (uint)_gl.GetInteger(GetPName.DrawFramebufferBinding);
        var target = BeginMultisample(width, height) ? _msaaFbo : output;
        // A multisample setup that just failed leaves its own (deleted) framebuffer bound.
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, target);

        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthFunc(DepthFunction.Lequal);
        _gl.DepthMask(true);
        _gl.Enable(EnableCap.Blend);
        // Premultiplied result in the target, which is what the compositor expects for a transparent layer.
        _gl.BlendFuncSeparate(
            BlendingFactor.SrcAlpha,
            BlendingFactor.OneMinusSrcAlpha,
            BlendingFactor.One,
            BlendingFactor.OneMinusSrcAlpha
        );
        _gl.FrontFace(FrontFaceDirection.Ccw);

        var setup = frame.Setup;
        if (frame.Pose.Visible && frame.Alpha > 0.001f)
        {
            // A fading Mii is drawn solid into the layer and then faded as a whole, so its insides don't show.
            if (frame.Alpha < 0.999f && BeginLayer(width, height))
            {
                DrawMii(frame, setup, target, width, height, fade: 1f, layerFadedParts: false);
                EndLayer(target, width, height, frame.Alpha);
            }
            else
            {
                DrawMii(frame, setup, target, width, height, frame.Alpha, layerFadedParts: frame.Alpha >= 0.999f);
            }
        }

        if (frame.Particles.Count > 0)
            _particles?.Draw(frame.Particles, setup.StageToWorld, setup.View, setup.Projection);

        if (target != output)
            EndMultisample(output, width, height);

        _gl.Disable(EnableCap.CullFace);
        _gl.BindVertexArray(0);
        _gl.UseProgram(0);
    }

    private void DrawMii(
        MiiGpuFrame frame,
        MiiRealtimeFrameSetup setup,
        uint target,
        int width,
        int height,
        float fade,
        bool layerFadedParts
    )
    {
        if (setup.HasBody)
            DrawBody(frame, setup, fade);
        IReadOnlyList<HeadPass> passes =
            frame.HeadPasses ?? (frame.Head is not null && frame.HeadKey is not null ? [new HeadPass(frame.HeadKey, frame.Head)] : []);

        // Solid passes first, so the faded ones (a part sliding out or in) are hidden behind them where they should be.
        var opaque = passes.Where(p => p.Alpha >= 0.999f && !p.OnTop).ToList();
        foreach (var pass in opaque)
            DrawHead(frame, setup, pass, pass.Alpha * fade);
        var faded = passes.Where(p => p.Alpha < 0.999f && !p.OnTop).ToList();
        for (var i = 0; i < faded.Count; i++)
        {
            var pass = faded[i];
            if (layerFadedParts && !IsFlat(pass))
            {
                // The faded passes that come after it hide it too: the part sliding in covers the one sliding out,
                // instead of the old part showing through the half-faded new one.
                DrawFaded(frame, setup, pass, [.. opaque, .. faded.Skip(i + 1)], target, width, height);
            }
            else
            {
                DrawHead(frame, setup, pass, pass.Alpha * fade);
            }
        }

        foreach (var pass in passes.Where(p => p.OnTop))
            DrawHead(frame, setup, pass, pass.Alpha * fade);
    }

    /// <summary>Whether a pass only draws the face mask: a flat decal, which fades fine by plain blending.</summary>
    private static bool IsFlat(HeadPass pass) =>
        pass.Head.All(mesh => mesh.Shape == HeadShape.Mask || pass.Shapes is { } shapes && !shapes(mesh.Shape));

    /// <summary>
    /// Fades a 3D part (e.g. hair sliding out) without seeing into it. Blended directly, its back and insides would
    /// show through its front (like the skin coloured inside of the hair). Instead it's drawn solid into an offscreen
    /// layer, behind the depth of what's in front of it, and that layer is faded onto the frame.
    /// </summary>
    private void DrawFaded(
        MiiGpuFrame frame,
        MiiRealtimeFrameSetup setup,
        HeadPass pass,
        IReadOnlyList<HeadPass> occluders,
        uint target,
        int width,
        int height
    )
    {
        if (!BeginLayer(width, height))
        {
            DrawHead(frame, setup, pass, pass.Alpha);
            return;
        }

        _gl.ColorMask(false, false, false, false);
        if (setup.HasBody)
            DrawBody(frame, setup, 1f);
        // See-through glasses don't hide what's behind them.
        foreach (var occluder in occluders)
            DrawHead(frame, setup, occluder, 1f, skip: shape => shape == HeadShape.Glass);
        _gl.ColorMask(true, true, true, true);

        DrawHead(frame, setup, pass, 1f);
        EndLayer(target, width, height, pass.Alpha);
    }

    /// <summary>Starts drawing into the (cleared) offscreen layer. False when the driver can't do that.</summary>
    private bool BeginLayer(int width, int height)
    {
        if (_layerBroken)
            return false;
        if (_layerFbo == 0 || _layerSize != (width, height))
        {
            DeleteLayer();
            _layerFbo = _gl.GenFramebuffer();
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _layerFbo);
            _layerTexture = CreateTargetTexture(width, height);
            _gl.FramebufferTexture2D(
                FramebufferTarget.Framebuffer,
                FramebufferAttachment.ColorAttachment0,
                TextureTarget.Texture2D,
                _layerTexture,
                0
            );
            _layerDepth = _gl.GenRenderbuffer();
            _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _layerDepth);
            _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)width, (uint)height);
            _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
            _gl.FramebufferRenderbuffer(
                FramebufferTarget.Framebuffer,
                FramebufferAttachment.DepthAttachment,
                RenderbufferTarget.Renderbuffer,
                _layerDepth
            );
            _layerSize = (width, height);
            if (_gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer) != GLEnum.FramebufferComplete)
            {
                // Plain blending from now on.
                _layerBroken = true;
                DeleteLayer();
                return false;
            }
        }
        else
        {
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _layerFbo);
        }

        _gl.Viewport(0, 0, (uint)width, (uint)height);
        _gl.ClearColor(0f, 0f, 0f, 0f);
        _gl.ClearDepth(1f);
        _gl.DepthMask(true);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        return true;
    }

    /// <summary>
    /// Starts drawing into the (cleared) multisampled frame, made or resized as needed. False when the driver can't
    /// multisample, and the frame is drawn straight into the target instead.
    /// </summary>
    private bool BeginMultisample(int width, int height)
    {
        if (_msaaBroken)
            return false;
        if (_msaaFbo == 0 || _msaaSize != (width, height))
        {
            DeleteMultisample();
            const GLEnum maxSamplesQuery = (GLEnum)0x8D57; // GL_MAX_SAMPLES
            var samples = Math.Min(MaxSamples, _gl.GetInteger(maxSamplesQuery));
            if (samples < 2)
            {
                _msaaBroken = true;
                return false;
            }

            _msaaFbo = _gl.GenFramebuffer();
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _msaaFbo);
            _msaaColor = _gl.GenRenderbuffer();
            _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _msaaColor);
            _gl.RenderbufferStorageMultisample(
                RenderbufferTarget.Renderbuffer,
                (uint)samples,
                InternalFormat.Rgba8,
                (uint)width,
                (uint)height
            );
            _gl.FramebufferRenderbuffer(
                FramebufferTarget.Framebuffer,
                FramebufferAttachment.ColorAttachment0,
                RenderbufferTarget.Renderbuffer,
                _msaaColor
            );
            _msaaDepth = _gl.GenRenderbuffer();
            _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _msaaDepth);
            _gl.RenderbufferStorageMultisample(
                RenderbufferTarget.Renderbuffer,
                (uint)samples,
                InternalFormat.DepthComponent24,
                (uint)width,
                (uint)height
            );
            _gl.FramebufferRenderbuffer(
                FramebufferTarget.Framebuffer,
                FramebufferAttachment.DepthAttachment,
                RenderbufferTarget.Renderbuffer,
                _msaaDepth
            );
            _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
            var complete = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer) == GLEnum.FramebufferComplete;

            // A plain texture of the same format to resolve into (blitting into the UI's framebuffer directly needs its
            // format to match exactly, which OpenGL ES doesn't promise).
            _resolveFbo = _gl.GenFramebuffer();
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _resolveFbo);
            _resolveTexture = CreateTargetTexture(width, height);
            _gl.FramebufferTexture2D(
                FramebufferTarget.Framebuffer,
                FramebufferAttachment.ColorAttachment0,
                TextureTarget.Texture2D,
                _resolveTexture,
                0
            );
            complete &= _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer) == GLEnum.FramebufferComplete;
            _msaaSize = (width, height);
            if (!complete)
            {
                _msaaBroken = true;
                DeleteMultisample();
                return false;
            }
        }

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _msaaFbo);
        _gl.Viewport(0, 0, (uint)width, (uint)height);
        _gl.ClearColor(0f, 0f, 0f, 0f);
        _gl.ClearDepth(1f);
        _gl.DepthMask(true);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        return true;
    }

    /// <summary>Resolves the multisampled frame and lays it over <paramref name="output"/>.</summary>
    private void EndMultisample(uint output, int width, int height)
    {
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _msaaFbo);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _resolveFbo);
        _gl.BlitFramebuffer(0, 0, width, height, 0, 0, width, height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        Composite(_resolveTexture, output, width, height, 1f);
    }

    private void DeleteMultisample()
    {
        if (_msaaFbo != 0)
            _gl.DeleteFramebuffer(_msaaFbo);
        if (_msaaColor != 0)
            _gl.DeleteRenderbuffer(_msaaColor);
        if (_msaaDepth != 0)
            _gl.DeleteRenderbuffer(_msaaDepth);
        if (_resolveFbo != 0)
            _gl.DeleteFramebuffer(_resolveFbo);
        if (_resolveTexture != 0)
            _gl.DeleteTexture(_resolveTexture);
        _msaaFbo = _msaaColor = _msaaDepth = _resolveFbo = _resolveTexture = 0;
        _msaaSize = default;
    }

    /// <summary>An RGBA8 texture to draw into, read back pixel for pixel.</summary>
    private uint CreateTargetTexture(int width, int height)
    {
        var texture = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, texture);
        _gl.TexImage2D(
            TextureTarget.Texture2D,
            0,
            InternalFormat.Rgba8,
            (uint)width,
            (uint)height,
            0,
            PixelFormat.Rgba,
            PixelType.UnsignedByte,
            null
        );
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        _gl.BindTexture(TextureTarget.Texture2D, 0);
        return texture;
    }

    /// <summary>Back to <paramref name="target"/>, and lays the layer over it at <paramref name="alpha"/>.</summary>
    private void EndLayer(uint target, int width, int height, float alpha) => Composite(_layerTexture, target, width, height, alpha);

    /// <summary>Lays a texture of premultiplied colour over <paramref name="target"/> at <paramref name="alpha"/>.</summary>
    private void Composite(uint texture, uint target, int width, int height, float alpha)
    {
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, target);
        _gl.Viewport(0, 0, (uint)width, (uint)height);
        _gl.Disable(EnableCap.DepthTest);
        _gl.Disable(EnableCap.CullFace);
        // The layer already holds premultiplied colour.
        _gl.BlendFuncSeparate(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        _gl.UseProgram(_compositeProgram);
        _gl.Uniform1(Uniform(_compositeProgram, "uTex"), 0);
        _gl.Uniform1(Uniform(_compositeProgram, "uAlpha"), alpha);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, texture);
        _gl.BindVertexArray(_emptyVao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        _gl.BindTexture(TextureTarget.Texture2D, 0);

        _gl.Enable(EnableCap.DepthTest);
        _gl.BlendFuncSeparate(
            BlendingFactor.SrcAlpha,
            BlendingFactor.OneMinusSrcAlpha,
            BlendingFactor.One,
            BlendingFactor.OneMinusSrcAlpha
        );
    }

    private void DeleteLayer()
    {
        if (_layerFbo != 0)
            _gl.DeleteFramebuffer(_layerFbo);
        if (_layerTexture != 0)
            _gl.DeleteTexture(_layerTexture);
        if (_layerDepth != 0)
            _gl.DeleteRenderbuffer(_layerDepth);
        _layerFbo = _layerTexture = _layerDepth = 0;
        _layerSize = default;
    }

    private void DrawBody(MiiGpuFrame frame, MiiRealtimeFrameSetup setup, float alpha)
    {
        var meshes = GetBody(MiiBodyModel.Get(setup.Female));
        _gl.UseProgram(_bodyProgram);
        SetLighting(_bodyProgram);
        SetMatrix(_bodyProgram, "uView", setup.View);
        SetMatrix(_bodyProgram, "uProj", setup.Projection);
        var bodyMatrix = setup.BodyMatrixFor(frame.Pose);
        var bones = stackalloc float[16 * 16];
        for (var i = 0; i < MiiSkeletonInfo.BoneCount; i++)
        {
            var m = frame.Pose.SkinMatrix[i] * bodyMatrix;
            System.Runtime.CompilerServices.Unsafe.CopyBlock(bones + i * 16, &m, 64);
        }

        _gl.UniformMatrix4(Uniform(_bodyProgram, "uBones"), 16, false, bones);
        _gl.Uniform1(Uniform(_bodyProgram, "uHighlightMask"), 0);
        _gl.Uniform1(Uniform(_bodyProgram, "uHoverMask"), frame.BodyHoverMask);
        SetVec4(_bodyProgram, "uTint", Vector4.Zero);
        SetLocked(_bodyProgram, frame);
        _gl.Uniform1(Uniform(_bodyProgram, "uAlpha"), alpha);
        _gl.Enable(EnableCap.CullFace);
        _gl.CullFace(TriangleFace.Back);
        foreach (var mesh in meshes)
        {
            var material = NativeMiiRenderer.BodyMaterial(mesh.IsPants);
            SetMaterial(_bodyProgram, material.Ambient, material.Diffuse, material.Specular, material.Power, material.Rim);
            SetVec4(_bodyProgram, "uColor", mesh.IsPants ? setup.PantsColor : setup.BodyColor);
            _gl.BindVertexArray(mesh.Vao);
            _gl.DrawElements(PrimitiveType.Triangles, (uint)mesh.IndexCount, DrawElementsType.UnsignedInt, null);
        }
    }

    private void DrawHead(MiiGpuFrame frame, MiiRealtimeFrameSetup setup, HeadPass pass, float alpha, Func<HeadShape, bool>? skip = null)
    {
        if (alpha <= 0.001f)
            return;
        var meshes = GetHead(pass.HeadKey, pass.Head);
        var maskTexture = pass.Mask is { } layer ? GetMaskLayer(layer) : 0u;
        _gl.UseProgram(_headProgram);
        SetLighting(_headProgram);
        SetMatrix(_headProgram, "uView", setup.View);
        SetMatrix(_headProgram, "uProj", setup.Projection);
        SetMatrix(_headProgram, "uModel", Matrix4x4.CreateTranslation(pass.Offset) * setup.HeadMatrix(frame.Pose));
        _gl.Uniform1(Uniform(_headProgram, "uAlpha"), alpha);
        _gl.Uniform1(Uniform(_headProgram, "uTex"), 0);
        SetLocked(_headProgram, frame);
        // Faded passes blend over what is there without hiding what is drawn after them.
        _gl.DepthMask(alpha >= 0.999f);
        foreach (var mesh in meshes)
        {
            var data = mesh.Head!;
            if (pass.Shapes is { } shapes && !shapes(data.Shape) || skip?.Invoke(data.Shape) == true)
                continue;
            var isMask = data.Shape == HeadShape.Mask;
            SetVec4(_headProgram, "uTint", pass.TintShapes is null || pass.TintShapes(data.Shape) ? pass.Tint : Vector4.Zero);
            var uvOffset = isMask ? pass.MaskUvOffset : Vector2.Zero;
            _gl.Uniform2(Uniform(_headProgram, "uUvOffset"), uvOffset.X, uvOffset.Y);
            SetVec4(_headProgram, "uUvClip", isMask && pass.MaskUvClip is { } clip ? clip : NoClip);
            if (data.DoubleSided)
            {
                _gl.Disable(EnableCap.CullFace);
            }
            else
            {
                _gl.Enable(EnableCap.CullFace);
                _gl.CullFace(TriangleFace.Back);
            }

            SetMaterial(_headProgram, data.Ambient, data.Diffuse, data.Specular, data.SpecularPower, data.RimColor);
            SetVec4(_headProgram, "uColor", data.Color);
            var texture = isMask && maskTexture != 0 ? maskTexture : mesh.Texture;
            _gl.Uniform1(Uniform(_headProgram, "uHasTex"), texture != 0 ? 1 : 0);
            _gl.ActiveTexture(TextureUnit.Texture0);
            _gl.BindTexture(TextureTarget.Texture2D, texture);
            _gl.BindVertexArray(mesh.Vao);
            _gl.DrawElements(PrimitiveType.Triangles, (uint)mesh.IndexCount, DrawElementsType.UnsignedInt, null);
        }

        _gl.BindTexture(TextureTarget.Texture2D, 0);
        _gl.DepthMask(true);
    }

    /// <summary>Uploads a mask layer the first time it is drawn; keeps the most recent few.</summary>
    private uint GetMaskLayer(MaskLayerPass layer)
    {
        if (_maskLayers.TryGetValue(layer.Key, out var existing))
        {
            _maskLayerOrder.Remove(layer.Key);
            _maskLayerOrder.AddFirst(layer.Key);
            return existing;
        }

        var texture = UploadTexture(layer.Texture.Pixels, layer.Texture.Width, layer.Texture.Height, TextureWrapMode.ClampToEdge);
        _maskLayers[layer.Key] = texture;
        _maskLayerOrder.AddFirst(layer.Key);
        while (_maskLayerOrder.Count > MaxMaskLayers)
        {
            var oldest = _maskLayerOrder.Last!.Value;
            _maskLayerOrder.RemoveLast();
            if (_maskLayers.Remove(oldest, out var old))
                _gl.DeleteTexture(old);
        }

        return texture;
    }

    private static TextureWrapMode WrapMode(MiiTextureWrap wrap) =>
        wrap switch
        {
            MiiTextureWrap.Repeat => TextureWrapMode.Repeat,
            MiiTextureWrap.Mirror => TextureWrapMode.MirroredRepeat,
            _ => TextureWrapMode.ClampToEdge,
        };

    private uint UploadTexture(byte[] pixels, int width, int height, TextureWrapMode wrap)
    {
        var texture = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, texture);
        fixed (byte* p = pixels)
            _gl.TexImage2D(
                TextureTarget.Texture2D,
                0,
                InternalFormat.Rgba8,
                (uint)width,
                (uint)height,
                0,
                PixelFormat.Rgba,
                PixelType.UnsignedByte,
                p
            );
        // Mipmapped: a 512 px face drawn small would otherwise sparkle.
        _gl.GenerateMipmap(TextureTarget.Texture2D);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)wrap);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)wrap);
        _gl.BindTexture(TextureTarget.Texture2D, 0);
        return texture;
    }

    /// <summary>Frees uploaded heads that are no longer needed (e.g. after the Mii changed).</summary>
    public void RetainHeads(IReadOnlySet<string> keep)
    {
        foreach (var key in _heads.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            var meshes = _heads[key];
            _heads.Remove(key);
            // Shared with a head that stays: leave the meshes uploaded.
            if (_heads.Values.Any(other => ReferenceEquals(other, meshes)))
                continue;
            foreach (var mesh in meshes)
                DeleteMesh(mesh);
        }
    }

    private GpuMesh[] GetBody(MiiBodyModel model)
    {
        if (_bodies.TryGetValue(model, out var existing))
            return existing;

        var meshes = new List<GpuMesh>();
        foreach (var mesh in model.Meshes)
        {
            var interleaved = new float[mesh.Positions.Length * 14];
            for (var v = 0; v < mesh.Positions.Length; v++)
            {
                var o = v * 14;
                interleaved[o] = mesh.Positions[v].X;
                interleaved[o + 1] = mesh.Positions[v].Y;
                interleaved[o + 2] = mesh.Positions[v].Z;
                interleaved[o + 3] = mesh.Normals[v].X;
                interleaved[o + 4] = mesh.Normals[v].Y;
                interleaved[o + 5] = mesh.Normals[v].Z;
                for (var k = 0; k < 4; k++)
                {
                    interleaved[o + 6 + k] = mesh.Joints[v * 4 + k];
                    interleaved[o + 10 + k] = mesh.Weights[v * 4 + k];
                }
            }

            var vao = _gl.GenVertexArray();
            _gl.BindVertexArray(vao);
            var vbo = UploadArray(interleaved);
            var ebo = UploadIndices(mesh.Indices);
            const uint stride = 14 * 4;
            Attribute(0, 3, stride, 0);
            Attribute(1, 3, stride, 12);
            Attribute(2, 4, stride, 24);
            Attribute(3, 4, stride, 40);
            _gl.BindVertexArray(0);
            meshes.Add(new GpuMesh(vao, vbo, ebo, mesh.Indices.Length, 0, null, mesh.IsPants));
        }

        return _bodies[model] = meshes.ToArray();
    }

    private GpuMesh[] GetHead(string key, IReadOnlyList<HeadMeshData> data)
    {
        if (_heads.TryGetValue(key, out var existing))
            return existing;
        // The same head under another key (e.g. a Mii that only got taller): share the uploaded meshes.
        foreach (var uploaded in _heads.Values)
        {
            if (uploaded.Length > 0 && ReferenceEquals(uploaded[0].Head, data.FirstOrDefault()))
                return _heads[key] = uploaded;
        }

        var meshes = new List<GpuMesh>();
        foreach (var mesh in data)
        {
            var count = mesh.Positions.Length;
            var interleaved = new float[count * 8];
            for (var v = 0; v < count; v++)
            {
                var o = v * 8;
                interleaved[o] = mesh.Positions[v].X;
                interleaved[o + 1] = mesh.Positions[v].Y;
                interleaved[o + 2] = mesh.Positions[v].Z;
                interleaved[o + 3] = mesh.Normals[v].X;
                interleaved[o + 4] = mesh.Normals[v].Y;
                interleaved[o + 5] = mesh.Normals[v].Z;
                interleaved[o + 6] = mesh.Texcoords[v].X;
                interleaved[o + 7] = mesh.Texcoords[v].Y;
            }

            var vao = _gl.GenVertexArray();
            _gl.BindVertexArray(vao);
            var vbo = UploadArray(interleaved);
            var ebo = UploadIndices(mesh.Indices);
            const uint stride = 8 * 4;
            Attribute(0, 3, stride, 0);
            Attribute(1, 3, stride, 12);
            Attribute(2, 2, stride, 24);
            _gl.BindVertexArray(0);

            uint texture = 0;
            if (mesh.Texture is { } image)
                texture = UploadTexture(image.Rgba, image.Width, image.Height, WrapMode(image.Wrap));

            meshes.Add(new GpuMesh(vao, vbo, ebo, mesh.Indices.Length, texture, mesh, false));
        }

        return _heads[key] = meshes.ToArray();
    }

    private uint UploadArray(float[] data)
    {
        var vbo = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);
        fixed (float* p = data)
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(data.Length * 4), p, BufferUsageARB.StaticDraw);
        return vbo;
    }

    private uint UploadIndices(int[] indices)
    {
        var ebo = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, ebo);
        fixed (int* p = indices)
            _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(indices.Length * 4), p, BufferUsageARB.StaticDraw);
        return ebo;
    }

    private void Attribute(uint index, int size, uint stride, int offset)
    {
        _gl.EnableVertexAttribArray(index);
        _gl.VertexAttribPointer(index, size, VertexAttribPointerType.Float, false, stride, (void*)offset);
    }

    private void SetLighting(uint program)
    {
        var (ambient, diffuse, specular, direction) = NativeMiiRenderer.LightConstants;
        SetVec3(program, "uLightAmb", ambient);
        SetVec3(program, "uLightDiff", diffuse);
        SetVec3(program, "uLightSpec", specular);
        SetVec3(program, "uLightDir", direction);
        var p = MiiLightingProfiles.Default;
        var profile =
            stackalloc float[] {
                p.AmbientScale,
                p.DirectionalLightInfluence,
                p.DiffuseScale,
                p.DiffuseFloor,
                p.SpecularScale,
                p.RimScale,
                p.RimPower,
            };
        _gl.Uniform1(Uniform(program, "uProfile"), 7, profile);
    }

    private void SetMaterial(uint program, Vector3 ambient, Vector3 diffuse, Vector3 specular, float power, Vector3 rim)
    {
        SetVec3(program, "uMatAmb", ambient);
        SetVec3(program, "uMatDiff", diffuse);
        SetVec3(program, "uMatSpec", specular);
        SetVec3(program, "uMatRim", rim);
        _gl.Uniform1(Uniform(program, "uSpecPow"), power);
    }

    private void SetLocked(uint program, MiiGpuFrame frame) =>
        SetVec4(program, "uLocked", frame.Locked is { } locked ? new Vector4(1f, locked.Seconds, locked.LinePitch, _height) : Vector4.Zero);

    private int Uniform(uint program, string name)
    {
        if (!_uniforms.TryGetValue((program, name), out var location))
            _uniforms[(program, name)] = location = _gl.GetUniformLocation(program, name);
        return location;
    }

    private void SetMatrix(uint program, string name, Matrix4x4 matrix) =>
        _gl.UniformMatrix4(Uniform(program, name), 1, false, (float*)&matrix);

    private void SetVec3(uint program, string name, Vector3 v) => _gl.Uniform3(Uniform(program, name), v.X, v.Y, v.Z);

    private void SetVec4(uint program, string name, Vector4 v) => _gl.Uniform4(Uniform(program, name), v.X, v.Y, v.Z, v.W);

    private uint CreateProgram(string vertexSource, string fragmentSource) => GlPrograms.Create(_gl, vertexSource, fragmentSource, "Mii");

    private void DeleteMesh(GpuMesh mesh)
    {
        _gl.DeleteVertexArray(mesh.Vao);
        _gl.DeleteBuffer(mesh.Vbo);
        _gl.DeleteBuffer(mesh.Ebo);
        if (mesh.Texture != 0)
            _gl.DeleteTexture(mesh.Texture);
    }

    public void Dispose()
    {
        foreach (var mesh in _heads.Values.SelectMany(m => m).Distinct().Concat(_bodies.Values.SelectMany(m => m)))
            DeleteMesh(mesh);
        _heads.Clear();
        _bodies.Clear();
        foreach (var texture in _maskLayers.Values)
            _gl.DeleteTexture(texture);
        _maskLayers.Clear();
        _maskLayerOrder.Clear();
        _gl.DeleteProgram(_headProgram);
        _gl.DeleteProgram(_bodyProgram);
        _gl.DeleteProgram(_compositeProgram);
        _gl.DeleteVertexArray(_emptyVao);
        DeleteLayer();
        DeleteMultisample();
        _particles?.Dispose();
    }
}
