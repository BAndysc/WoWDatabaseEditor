using System.Runtime.InteropServices;
using Hexa.NET.ImGui;
using TheEngine.Resources;
using TheEngine.Components;
using TheEngine.Data;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheMaths;
using Veldrid;

namespace TheEngine.Managers
{
    public partial class UIManager : IUIManager, System.IDisposable
    {
        private readonly Engine engine;
        private readonly ICameraManager cameraManager;
        private readonly IEntityManager entityManager;
        private readonly Material<SdfMaterialData_t> material;
        private readonly Material<WorldTextMaterialData_t> worldMaterial;
        private readonly IMesh quad;
        private Vector4[] glyphUVs = new Vector4[1];
        private Vector4[] glyphPositions = new Vector4[1];
        private ImGuiController imGuiController;

        // World text is accumulated for the whole frame and flushed as one instanced draw per font:
        // every glyph of every label is one instance, indexed by gl_InstanceIndex into shared
        // per-glyph buffers. This keeps set=1 identical across all labels (bound once) instead of
        // allocating/updating a fresh descriptor set per label. See FlushWorldText.
        private readonly Dictionary<string, WorldTextBatch> worldTextBatches = new();
        private readonly Stack<WorldTextBatch> worldTextBatchPool = new();

        private sealed class WorldTextBatch
        {
            public ITexture FontTexture = null!;
            public Matrix[] Models = new Matrix[256];
            public Vector4[] Positions = new Vector4[256];
            public Vector4[] Uvs = new Vector4[256];
            public Int4[] DrawData = new Int4[256];
            public int Count;

            public void Append(in Matrix model, in Vector4 position, in Vector4 uv, in Int4 drawData)
            {
                if (Count == Models.Length)
                {
                    int cap = Models.Length * 2;
                    Array.Resize(ref Models, cap);
                    Array.Resize(ref Positions, cap);
                    Array.Resize(ref Uvs, cap);
                    Array.Resize(ref DrawData, cap);
                }
                Models[Count] = model;
                Positions[Count] = position;
                Uvs[Count] = uv;
                DrawData[Count] = drawData;
                Count++;
            }
        }

        private static int PackColor(Vector4 c)
        {
            static int B(float v) => (int)(Math.Clamp(v, 0f, 1f) * 255f + 0.5f);
            return B(c.X) | (B(c.Y) << 8) | (B(c.Z) << 16) | (B(c.W) << 24);
        }

        private WorldTextBatch GetWorldTextBatch(string font)
        {
            if (!worldTextBatches.TryGetValue(font, out var batch))
            {
                batch = worldTextBatchPool.Count > 0 ? worldTextBatchPool.Pop() : new WorldTextBatch();
                batch.Count = 0;
                batch.FontTexture = engine.fontManager.GetTexture(font);
                worldTextBatches[font] = batch;
            }
            return batch;
        }

        private float Scaling => engine.WindowHost.DpiScaling;

        private Resources.Pipeline worldPipeline;
        private Resources.Pipeline uiPipeline;

        public struct DrawTextData : IComponentData
        {
            /// <summary>index of the font in the font manager</summary>
            public int font;
            /// <summary>change it with <see cref="Utf8StringArena.Set"/> of <see cref="Engine.Strings"/></summary>
            public Utf8String text;
            // see WorldTextStyle
            public float fontSize;
            public Vector2 pivot;
            public float lift;
            public float visibilityDistance;
            public Vector4 color;
            public Vector4 borderColor;
            public Vector4 backgroundColor;
            public bool hasTail;
            public bool keepsReadableSize;
            public bool hiddenByWorld;

            public static void OnRemoved(Engine engine, Entity entity, ref DrawTextData data) => engine.Strings.Free(ref data.text);
        }

        private char[] textBuffer = new char[256];
        
        private Archetype persistentTextArchetype;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct SdfMaterialData_t
        {
            public Vector4 fillColor;
            public int mode;
            public BindlessTextureId fontIndex; // bindless index of the font atlas (or empty texture for boxes)
            public int padding2;
            public int padding3;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct WorldTextMaterialData_t
        {
            public BindlessTextureId fontIndex;
            public BindlessTextureId depthIndex;
            public float depthScale;
            public int padding;
        }

        // world_text.frag
        [Flags]
        private enum LabelFlags
        {
            Box = 1,
            Tail = 2,
            HiddenByWorld = 4
        }

        private const float BubbleTailHeight = 0.13f;
        private const float BackgroundPaddingX = 0.13f;
        private const float BackgroundPaddingY = 0.07f;

        // a name (0.25 yards) is 14 - 19 pixels high
        private const float MinPixelsPerYard = 56;
        private const float MaxPixelsPerYard = 76;

        public int LabelSizeRange => BitConverter.HalfToUInt16Bits((System.Half)(MinPixelsPerYard * Scaling)) |
                                     BitConverter.HalfToUInt16Bits((System.Half)(MaxPixelsPerYard * Scaling)) << 16;

        private readonly List<(DrawTextData data, Vector3 position)> visibleLabels = new();
        private readonly List<(float distanceSquare, int index)> labelOrder = new();

        public UIManager(Engine engine)
        {
            this.engine = engine;
            entityManager = engine.EntityManager;
            cameraManager = engine.CameraManager;
            persistentTextArchetype = entityManager.NewArchetype()
                .WithComponentData<DrawTextData>()
                .WithComponentData<DisabledObjectBit>()
                .WithComponentData<RenderEnabledBit>()
                .WithComponentData<LocalToWorld>();

            var worldTextShader = engine.ShaderManager.LoadShader("internalShaders/world_text.json");

            worldPipeline = this.engine.pipelineManager.CreatePipeline(worldTextShader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
            {
                BlendState = new BlendStateDescription()
                {
                    AttachmentStates = new []
                    {
                        new BlendAttachmentDescription(true, BlendFactor.SourceAlpha, BlendFactor.InverseSourceAlpha, BlendFunction.Add, BlendFactor.SourceAlpha, BlendFactor.InverseSourceAlpha, BlendFunction.Add)
                    }
                },
                DepthStencilState = DepthStencilStateDescription.Disabled,
                RasterizerState = RasterizerStateDescription.CullNone
            }, false);

            var textShader = engine.ShaderManager.LoadShader("internalShaders/sdf.json");

            uiPipeline = this.engine.pipelineManager.CreatePipeline(textShader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
            {
                BlendState = new BlendStateDescription()
                {
                    AttachmentStates = new []
                    {
                        new BlendAttachmentDescription(true, BlendFactor.One, BlendFactor.InverseSourceAlpha, BlendFunction.Add, BlendFactor.One, BlendFactor.InverseSourceAlpha, BlendFunction.Add)
                    }
                },
                DepthStencilState = DepthStencilStateDescription.Disabled,
                RasterizerState = RasterizerStateDescription.CullNone
            }, false);

            worldMaterial = engine.MaterialManager.CreateMaterial<WorldTextMaterialData_t>(worldPipeline);
            // worldMaterial.BlendingEnabled = true;
            // worldMaterial.SourceBlending = Blending.SrcAlpha;
            // worldMaterial.DestinationBlending = Blending.OneMinusSrcAlpha;
            // worldMaterial.Culling = CullingMode.Off;
            // worldMaterial.ZWrite = false;
            // worldMaterial.DepthTesting = DepthCompare.Always;

            material = engine.MaterialManager.CreateMaterial<SdfMaterialData_t>(uiPipeline);
            // material.BlendingEnabled = true;
            // material.SourceBlending = Blending.One;
            // material.DestinationBlending = Blending.OneMinusSrcAlpha;
            // material.Culling = CullingMode.Off;
            // material.ZWrite = false;
            // material.DepthTesting = DepthCompare.Always;
            quad = engine.MeshManager.CreateMesh(new MeshData(new Vector3[]
            {
                new(0, 0, 0),
                new(1, 0, 0),
                new(1, 1, 0),
                new(0, 1, 0)
            }, null, new Vector2[]
            {
                new(0, 1),
                new(1, 1),
                new(1, 0),
                new(0, 0),
            }, new ushort[] { 0, 1,2, 2, 3, 0 }));

            imGuiController = new ImGuiController(engine);
        }

        public void Dispose()
        {
            engine.MeshManager.DisposeMesh(quad);
            imGuiController.Dispose();
        }

        private (INativeBuffer positions, INativeBuffer uvs) UploadGlyphs(int glyphsCount)
        {
            var commandList = engine.renderManager.CommandList;
            var positions = commandList.UploadTransientBuffer((ReadOnlySpan<Vector4>)glyphPositions.AsSpan(0, glyphsCount));
            var uvs = commandList.UploadTransientBuffer((ReadOnlySpan<Vector4>)glyphUVs.AsSpan(0, glyphsCount));
            return (positions, uvs);
        }

        // re-queues an already-uploaded glyph slice for the next material bind - lets one upload
        // back two draws (RenderInstancedIndirect + Render in DrawText) without re-streaming it.
        private void BindGlyphs(in (INativeBuffer positions, INativeBuffer uvs) glyphs)
        {
            var commandList = engine.renderManager.CommandList;
            commandList.SetBuffer(ShaderUniforms.GlyphPositions, glyphs.positions);
            commandList.SetBuffer(ShaderUniforms.GlyphUVs, glyphs.uvs);
        }

        private void SetupDocking()
        {
            var viewport = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(viewport.Pos);
            ImGui.SetNextWindowSize(viewport.Size / ImGui.GetIO().DisplayFramebufferScale);
            ImGui.SetNextWindowViewport(viewport.ID);

            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
            ImGui.Begin("Root"u8, ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoTitleBar |
                                ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoResize |
                                ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoNavFocus |
                                ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.MenuBar);
            ImGui.PopStyleVar(2);

            ImGui.DockSpace(ImGui.GetID("3D Dockspace"u8), Vector2.Zero, ImGuiDockNodeFlags.PassthruCentralNode);

            if (ImGui.BeginMenuBar())
            {
                OnMenuBarDraw?.Invoke();
                ImGui.EndMenuBar();
            }
            ImGui.End();
        }

        internal void UpdateGui(float delta)
        {
            imGuiController.UpdateImGui(delta);

            SetupDocking();
        }

        private partial struct Render3DTextJob : IJob
        {
            private IChunkDataIterator itr;
            private ComponentDataAccess<LocalToWorld> matrices;
            private ComponentDataAccess<DisabledObjectBit> disabledAccess;
            private ComponentDataAccess<RenderEnabledBit> renderEnabledBit;
            private ComponentDataAccess<DrawTextData> datas;

            public UIManager owner;
            public Vector3 cameraPos;

            public void Execute(int start, int end)
            {
                for (int i = start; i < end; ++i)
                {
                    if (disabledAccess[i])
                        continue;
                    if (renderEnabledBit[i].Layer > 0 &&
                        !owner.engine.renderManager.IsRenderLayerEnabled(renderEnabledBit[i].Layer))
                        continue;
                    ref var data = ref datas[i];
                    var position = matrices[i].Position;
                    var distanceSquare = (position - cameraPos).LengthSquared();
                    if (distanceSquare < data.visibilityDistance * data.visibilityDistance)
                    {
                        owner.labelOrder.Add((distanceSquare, owner.visibleLabels.Count));
                        owner.visibleLabels.Add((data, position));
                    }
                }
            }
        }

        // valid until the next call
        private ReadOnlySpan<char> Decode(in Utf8String text)
        {
            if (textBuffer.Length < text.Length) // there are never more chars than bytes
                textBuffer = new char[text.Length * 2];
            return textBuffer.AsSpan(0, System.Text.Encoding.UTF8.GetChars(text.AsSpan(), textBuffer));
        }

        internal void Render3D()
        {
            var cameraPos = cameraManager.MainCamera.Transform.Position;
            new Render3DTextJob { owner = this, cameraPos = cameraPos }.Run(persistentTextArchetype);

            // the nearest ones on the top
            labelOrder.Sort(static (a, b) => b.distanceSquare.CompareTo(a.distanceSquare));
            var labels = CollectionsMarshal.AsSpan(visibleLabels);
            HideCoveredLabels(labels);
            for (int order = 0; order < labelOrder.Count; ++order)
            {
                if (coveredLabels[order])
                    continue;
                var (distanceSquare, index) = labelOrder[order];
                ref var data = ref labels[index].data;
                // fades out instead of vanishing
                var opacity = Math.Clamp((data.visibilityDistance - MathF.Sqrt(distanceSquare)) / (data.visibilityDistance * 0.25f), 0, 1);
                AppendLabel(Decode(data.text), engine.fontManager.Names[data.font], labels[index].position, in data, opacity);
            }
            labelOrder.Clear();
            visibleLabels.Clear();
            FlushWorldText();
        }

        // how much of a label counts as its place: labels which only touch are both shown
        private const float LabelCore = 0.7f;
        private readonly List<bool> coveredLabels = new();
        private readonly List<Vector4> shownLabelRects = new();

        /// <summary>A crowd in one place has its names one over another and none can be read: of the labels which
        /// would cover each other only the nearest is drawn. A text on a background (what somebody says) is never
        /// taken away.</summary>
        private void HideCoveredLabels(Span<(DrawTextData data, Vector3 position)> labels)
        {
            coveredLabels.Clear();
            shownLabelRects.Clear();
            for (int i = 0; i < labelOrder.Count; ++i)
                coveredLabels.Add(false);
            var camera = cameraManager.MainCamera;
            var view = camera.ViewMatrix;
            var projection = camera.ProjectionMatrix;
            float viewHeight = engine.gameView.ViewRect.Height;
            // from the nearest
            for (int order = labelOrder.Count - 1; order >= 0; --order)
            {
                ref var data = ref labels[labelOrder[order].index].data;
                var limits = data.keepsReadableSize ? Scaling : 0;
                var size = MeasureText(engine.fontManager.Names[data.font], Decode(data.text), data.fontSize);
                if (!WorldLabelMath.TryGetRect(in view, in projection, viewHeight, labels[labelOrder[order].index].position, size,
                        data.pivot, data.lift, MinPixelsPerYard * limits, MaxPixelsPerYard * limits, out var min, out var max))
                    continue;
                var middle = (min + max) / 2;
                var half = (max - min) / 2 * LabelCore;
                var rect = new Vector4(middle.X - half.X, middle.Y - half.Y, middle.X + half.X, middle.Y + half.Y);
                bool covered = false;
                if (data.backgroundColor.W <= 0)
                {
                    foreach (var shown in shownLabelRects)
                    {
                        if (rect.X < shown.Z && rect.Z > shown.X && rect.Y < shown.W && rect.W > shown.Y)
                        {
                            covered = true;
                            break;
                        }
                    }
                }
                coveredLabels[order] = covered;
                if (!covered)
                    shownLabelRects.Add(rect);
            }
        }

        // Uploads each font's accumulated glyphs into shared per-glyph buffers and issues one
        // instanced draw per font. set=1 is identical for every glyph in the batch, so it's bound
        // once per font instead of once per label.
        private void FlushWorldText()
        {
            if (worldTextBatches.Count == 0)
                return;

            var (depth, depthScale) = engine.renderManager.PrepareSceneDepthForSampling();
            var commandList = engine.renderManager.CommandList;
            foreach (var (_, batch) in worldTextBatches)
            {
                int n = batch.Count;
                if (n == 0)
                {
                    worldTextBatchPool.Push(batch);
                    continue;
                }

                var modelsBuffer = commandList.UploadTransientBuffer((ReadOnlySpan<Matrix>)batch.Models.AsSpan(0, n));
                var positionsBuffer = commandList.UploadTransientBuffer((ReadOnlySpan<Vector4>)batch.Positions.AsSpan(0, n));
                var uvsBuffer = commandList.UploadTransientBuffer((ReadOnlySpan<Vector4>)batch.Uvs.AsSpan(0, n));
                var drawDataBuffer = commandList.UploadTransientBuffer((ReadOnlySpan<Int4>)batch.DrawData.AsSpan(0, n));

                // world_text.vert reads its transform through the instancing SSBOs (model = per-glyph
                // label matrix). inverseModel is unused by the shader, so it reuses the models buffer.
                commandList.SetBuffer(ShaderUniforms.InstancingModels, modelsBuffer);
                commandList.SetBuffer(ShaderUniforms.InstancingInverseModels, modelsBuffer);
                commandList.SetBuffer(ShaderUniforms.InstancingDrawData, drawDataBuffer);
                commandList.SetBuffer(ShaderUniforms.GlyphPositions, positionsBuffer);
                commandList.SetBuffer(ShaderUniforms.GlyphUVs, uvsBuffer);

                WorldTextMaterialData_t worldData = new()
                {
                    fontIndex = engine.TextureManager.GetBindlessIndex(batch.FontTexture),
                    depthIndex = engine.TextureManager.GetBindlessIndex(depth),
                    depthScale = depthScale
                };
                worldMaterial.SetMaterialData(ref worldData);
                engine.RenderManager.RenderInstancedIndirect(quad, worldMaterial, ShaderPassType.Forward, 0, n);

                worldTextBatchPool.Push(batch);
            }
            worldTextBatches.Clear();
        }

        internal void Render()
        {
            // using var ui = BeginImmediateDrawRel(0, 1, 0, 1);
            // ui.BeginVerticalBox(new Vector4(0, 0, 0, 0.5f), 2);
            // var em = engine.entityManager;
            // foreach (var a in em.DataManager.Archetypes)
            // {
            //     if (a.Length == 0)
            //         continue;
            //     
            //     ui.Text("calibri", a.Archetype.ToString() +": " + a.Length, 10, Vector4.One);
            // }

            imGuiController.Render();
        }

        public void DrawBox(float x, float y, float w, float h, Vector4 color)
        {
            SdfMaterialData_t data = new() { fillColor = color, mode = 1, fontIndex = engine.TextureManager.GetBindlessIndex(engine.TextureManager.EmptyTexture) };
            material.SetMaterialData(ref data);
            
            glyphPositions[0] = new Vector4(x, y + h, w, h);
            glyphUVs[0] = new Vector4(0);
            BindGlyphs(UploadGlyphs(1));
            engine.RenderManager.RenderInstancedIndirect(quad, material, ShaderPassType.Forward, 0, 1);
        }

        private DrawTextData CreateTextData(in WorldTextStyle style) => new()
        {
            font = engine.fontManager.GetIndex(style.Font),
            fontSize = style.FontSize,
            pivot = style.Pivot,
            lift = style.Lift,
            visibilityDistance = style.VisibilityDistance,
            color = style.Color,
            borderColor = style.BorderColor,
            backgroundColor = style.BackgroundColor,
            hasTail = style.HasTail,
            keepsReadableSize = style.KeepsReadableSize,
            hiddenByWorld = style.HiddenByWorld
        };

        public Entity CreateWorldText(string text, in WorldTextStyle style)
        {
            var data = CreateTextData(in style);
            data.text = engine.Strings.Allocate(text);
            var entity = entityManager.CreateEntity(persistentTextArchetype, text);
            entityManager.GetComponent<DrawTextData>(entity) = data;
            entityManager.GetComponent<LocalToWorld>(entity).Matrix = Matrix.Identity;
            return entity;
        }

        public void DrawWorldText(ReadOnlySpan<char> text, Vector3 position, in WorldTextStyle style)
        {
            var data = CreateTextData(in style);
            AppendLabel(text, style.Font, position, in data, 1);
        }

        public bool TryGetWorldTextRect(ReadOnlySpan<char> text, Vector3 position, in WorldTextStyle style, out Vector2 min, out Vector2 max)
        {
            var camera = engine.CameraManager.MainCamera;
            var limits = style.KeepsReadableSize ? Scaling : 0;
            return WorldLabelMath.TryGetRect(camera.ViewMatrix, camera.ProjectionMatrix, engine.gameView.ViewRect.Height, position,
                MeasureText(style.Font, text, style.FontSize), style.Pivot, style.Lift,
                MinPixelsPerYard * limits, MaxPixelsPerYard * limits, out min, out max);
        }

        private const string BarFont = "droidsans"; // bars go with the texts of this font: one draw for all of them
        // the frame around the filled part
        private const float BarFrame = 0.02f;

        public void DrawWorldBar(Vector3 position, float fill, in WorldBarStyle style)
        {
            var batch = GetWorldTextBatch(BarFont);
            var model = Matrix.CreateTranslation(position);
            var sizeRange = style.KeepsReadableSize ? LabelSizeRange : 0;
            int flags = (int)(LabelFlags.Box | (style.HiddenByWorld ? LabelFlags.HiddenByWorld : 0));
            // y goes down, a box is given by its left bottom corner
            float left = -style.Width / 2;
            float bottom = -style.Lift;
            var frame = new Vector4(left - BarFrame, bottom + BarFrame, style.Width + 2 * BarFrame, style.Height + 2 * BarFrame);
            batch.Append(in model, in frame, default, new Int4(PackColor(style.BackgroundColor), flags, PackColor(style.BackgroundColor), sizeRange));
            fill = Math.Clamp(fill, 0, 1);
            if (fill <= 0)
                return;
            var filled = new Vector4(left, bottom, style.Width * fill, style.Height);
            batch.Append(in model, in filled, default, new Int4(PackColor(style.Color), flags, PackColor(style.Color), sizeRange));
        }

        private void AppendLabel(ReadOnlySpan<char> text, string font, Vector3 position, in DrawTextData data, float opacity)
        {
            if (text.IsEmpty)
                return;
            var fontDef = engine.fontManager.GetFont(font);
            var batch = GetWorldTextBatch(font);
            var size = MeasureText(font, text, data.fontSize);
            var model = Matrix.CreateTranslation(position);
            var sizeRange = data.keepsReadableSize ? LabelSizeRange : 0;
            var flags = data.hiddenByWorld ? LabelFlags.HiddenByWorld : 0;
            bool hasBackground = data.backgroundColor.W > 0;

            // y goes down
            float top = -size.Y * data.pivot.Y - data.lift;
            float left = -size.X * data.pivot.X;
            if (hasBackground)
            {
                var tail = data.hasTail ? BubbleTailHeight : 0;
                top -= tail + BackgroundPaddingY;
                var box = new Vector4(left - BackgroundPaddingX, top + size.Y + BackgroundPaddingY + tail,
                    size.X + 2 * BackgroundPaddingX, size.Y + 2 * BackgroundPaddingY + tail);
                batch.Append(in model, in box, default, new Int4(PackColor(data.backgroundColor with { W = data.backgroundColor.W * opacity }),
                    (int)(flags | LabelFlags.Box | (data.hasTail ? LabelFlags.Tail : 0)), PackColor(data.borderColor), sizeRange));
            }

            var glyphData = new Int4(PackColor(data.color with { W = data.color.W * opacity }), (int)flags,
                hasBackground ? 0 : PackColor(data.borderColor), sizeRange);
            var scale = data.fontSize / fontDef.BaseSize;
            float y = top;
            while (true)
            {
                var end = text.IndexOf('\n');
                var line = end == -1 ? text : text.Slice(0, end);

                float width = 0;
                foreach (var chr in line)
                    width += fontDef.GetChar(chr).xAdv * scale;
                float x = left + (size.X - width) * data.pivot.X;

                foreach (var chr in line)
                {
                    ref var charDef = ref fontDef.GetChar(chr);
                    if (charDef.w > 0)
                    {
                        var uv = new Vector4((float)charDef.x / fontDef.Width, (float)charDef.y / fontDef.Height,
                            (float)charDef.w / fontDef.Width, (float)charDef.h / fontDef.Height);
                        var rect = new Vector4(x + charDef.xOff * scale, y + (charDef.h + charDef.yOff) * scale, charDef.w * scale, charDef.h * scale);
                        batch.Append(in model, in rect, in uv, in glyphData);
                    }
                    x += charDef.xAdv * scale;
                }

                if (end == -1)
                    break;
                text = text.Slice(end + 1);
                y += fontDef.LineHeight * scale;
            }
        }

        public void DrawText(string font, ReadOnlySpan<char> text, float fontSize, float x, float y, float? maxWidth, Vector4 color)
        {
            var fontDef = engine.fontManager.GetFont(font);
            SdfMaterialData_t data = new() { fillColor = color, mode = 0, fontIndex = engine.TextureManager.GetBindlessIndex(engine.fontManager.GetTexture(font)) };
            material.SetMaterialData(ref data);

            fontSize = fontSize / fontDef.BaseSize;

            int glyphsCount = 0;
            if (glyphPositions.Length < text.Length)
            {
                glyphPositions = new Vector4[text.Length];
                glyphUVs = new Vector4[text.Length];
            }
            
            float xPixel = x;
            float yPixel = y;
            foreach (var chr in text)
            {
                if (chr == '\n')
                {
                    yPixel += fontDef.LineHeight * fontSize;
                    xPixel = (int)x;
                    continue;
                }
                
                ref var charDef = ref fontDef.GetChar(chr);

                Vector4 glyphUv = new Vector4(1.0f * charDef.x / fontDef.Width,
                    1.0f * charDef.y / fontDef.Height,
                    1.0f * charDef.w / fontDef.Width,
                    1.0f * charDef.h / fontDef.Height);

                Vector4 glyphPosition = new Vector4(xPixel + charDef.xOff * fontSize, yPixel  + charDef.h * fontSize + charDef.yOff * fontSize, charDef.w * fontSize, charDef.h * fontSize);
                
                glyphUVs[glyphsCount] = glyphUv;
                glyphPositions[glyphsCount++]  = glyphPosition;
                
                xPixel += charDef.xAdv * fontSize;
            }
            
            var glyphs = UploadGlyphs(glyphsCount);
            BindGlyphs(glyphs);
            engine.RenderManager.RenderInstancedIndirect(quad, material, ShaderPassType.Forward, 0, glyphsCount);
            BindGlyphs(glyphs);
            engine.RenderManager.Render(quad, material, ShaderPassType.Forward, 0, Matrix.Identity);
        }

        public Vector2 MeasureText(string font, ReadOnlySpan<char> text, float fontSize)
        {
            return engine.FontManager.MeasureText(font, text, fontSize);
        }

        public Border BorderDrawing(Vector4 color, float padding, IDrawingCommand child)
        {
            return new Border(this, color, padding, child);
        }

        public Text TextDrawing(string font, string str, float size, Vector4 color)
        {
            return new Text(this, str, font, size, color);
        }

        public VerticalGroup VerticalLayoutDrawing(params IDrawingCommand[] commands)
        {
            return new VerticalGroup(commands);
        }

        public class Stretch : IDrawingCommand
        {
            private readonly float minWidth;
            private readonly float minHeight;

            public Stretch(float minWidth, float minHeight)
            {
                this.minWidth = minWidth;
                this.minHeight = minHeight;
            }

            public Vector2 Measure()
            {
                return new Vector2(minWidth, minHeight);
            }

            public Vector2 Draw(float x, float y, float width, float height)
            {
                return new Vector2(width, height);
            }
        }

        public class Text : IDrawingCommand
        {
            private readonly UIManager uiManager;
            private readonly string str;
            private readonly string font;
            private readonly float size;
            private readonly Vector4 color;

            public Text(UIManager uiManager, string str, string font, float size, Vector4 color)
            {
                this.uiManager = uiManager;
                this.str = str;
                this.font = font;
                this.size = size * uiManager.Scaling;
                this.color = color;
            }
            
            public Vector2 Measure()
            {
                return uiManager.MeasureText(font, str, size);
            }

            public Vector2 Draw(float x, float y, float w, float h)
            {
                uiManager.DrawText(font, str, size, x, y, null, color);
                return Measure();
            }
        }

        public class HorizontalGroup : IChildContainer
        {
            private List<IDrawingCommand> children;
            public HorizontalGroup(params IDrawingCommand[] children)
            {
                this.children = children.ToList();
            }

            public HorizontalGroup()
            {
                children = new();
            }

            public void Add(IDrawingCommand child)
            {
                children.Add(child);
            }
            
            public Vector2 Measure()
            {
                float totalX = 0;
                float maxY = 0;
                foreach (var child in children)
                {
                    var size = child.Measure();
                    totalX += size.X;
                    maxY = Math.Max(size.Y, maxY);
                    
                }
                return new Vector2(totalX, maxY);
            }

            public Vector2 Draw(float x, float y, float w, float h)
            {
                float maxY = 0;
                var total = Measure();
                var stretchSize = w - total.X;
                foreach (var child in children)
                {
                    var measure = child.Measure();
                    var size = child.Draw(x, y, Math.Max(measure.X, stretchSize), h);
                    if (size.X > measure.X)
                        stretchSize -= (size.X - measure.X);
                    x += size.X;
                    maxY = Math.Max(size.Y, maxY);
                }
                return new Vector2(x, maxY);
            }
        }

        public interface IChildContainer : IDrawingCommand
        {
            void Add(IDrawingCommand child);
        }
        
        public class VerticalGroup : IChildContainer
        {
            private List<IDrawingCommand> children;
            public VerticalGroup(params IDrawingCommand[] children)
            {
                this.children = children.ToList();
            }

            public VerticalGroup()
            {
                children = new();
            }

            public void Add(IDrawingCommand child)
            {
                children.Add(child);
            }
            
            public Vector2 Measure()
            {
                float totalY = 0;
                float maxX = 0;
                foreach (var child in children)
                {
                    var size = child.Measure();
                    totalY += size.Y;
                    maxX = Math.Max(size.X, maxX);
                    
                }
                return new Vector2(maxX, totalY);
            }

            public Vector2 Draw(float x, float y, float w, float h)
            {
                float maxX = 0;
                foreach (var child in children)
                {
                    var measure = child.Measure();
                    var size = child.Draw(x, y, w, measure.Y);
                    y += size.Y;
                    maxX = Math.Max(size.X, maxX);
                }
                return new Vector2(maxX, y);
            }
        }
        
        public class Border : IDrawingCommand
        {
            private readonly UIManager uiManager;
            private readonly Vector4 color;
            private readonly float padding;
            private readonly IDrawingCommand? child;
            private readonly float minWidth;
            private readonly float minHeight;

            public Border(UIManager uiManager, Vector4 color, float padding, IDrawingCommand? child, float minWidth = 0, float minHeight = 0)
            {
                this.uiManager = uiManager;
                this.color = color;
                this.padding = padding * uiManager.Scaling;
                this.child = child;
                this.minWidth = minWidth * uiManager.Scaling;
                this.minHeight = minHeight * uiManager.Scaling;
            }

            public Vector2 Measure()
            {
                var desired = new Vector2(padding * 2) + (child?.Measure() ?? Vector2.Zero);
                return new Vector2(Math.Max(desired.X, minWidth), Math.Max(desired.Y, minHeight));
            }

            public Vector2 Draw(float x, float y, float w, float h)
            {
                var size = Measure();
                uiManager.DrawBox(x, y, w, h, color);
                child?.Draw(x + padding, y + padding, w - 2 * padding, h - 2 * padding);
                return new Vector2(w, h);
            }
        }
        
        public IImGui BeginImmediateDrawAbs(float x, float y)
        {
            return new TheImGui(this, new Vector2(x, y), false, Vector2.Zero);
        }

        public IImGui BeginImmediateDrawRel(float x, float y, float pivotX, float pivotY)
        {
            return new TheImGui(this, new Vector2(x, y), true, new Vector2(pivotX, pivotY));
        }

        public event Action? OnMenuBarDraw;

        internal class TheImGui : IImGui
        {
            private readonly UIManager uiManager;
            private readonly Vector2 position;
            private readonly bool relative;
            private readonly Vector2 pivot;
            private IDrawingCommand? root;
            private Stack<IChildContainer> parents = new();

            public TheImGui(UIManager uiManager, Vector2 position, bool relative, Vector2 pivot)
            {
                this.uiManager = uiManager;
                this.position = position;
                this.relative = relative;
                this.pivot = pivot;
            }

            public void BeginVerticalBox(Vector4 color, float padding)
            {
                var group = new VerticalGroup();
                var border = new Border(uiManager, color, padding, group);
                if (root == null)
                {
                    root = border;
                }
                else
                {
                    if (parents.TryPeek(out var parent))
                        parent.Add(border);
                }
                parents.Push(group);
            }

            public void BeginHorizontalBox()
            {
                var group = new HorizontalGroup();
                if (root == null)
                {
                    root = group;
                }
                else
                {
                    if (parents.TryPeek(out var parent))
                        parent.Add(group);
                }
                parents.Push(group);
            }

            public void EndBox()
            {
                parents.Pop();
            }

            public void Rectangle(Vector4 color, float padding, float width, float height)
            {
                var border = new Border(uiManager, color, padding, null, width, height);
                if (parents.TryPeek(out var parent))
                    parent.Add(border);
            }

            public void StretchFill(float minWidth, float minHeight)
            {
                var s = new Stretch(minWidth, minHeight);
                if (parents.TryPeek(out var parent))
                    parent.Add(s);
            }

            public void Text(string font, string str, float size, Vector4 color)
            {
                var t = new Text(uiManager, str, font, size, color);
                if (parents.TryPeek(out var parent))
                    parent.Add(t);
            }

            public void Dispose()
            {
                if (root == null)
                    return;
                var measure = root.Measure();
                float posX = position.X;
                float posY = position.Y;
                if (relative)
                {
                    posY = position.Y * uiManager.engine.WindowHost.WindowHeight;
                    posX = position.X * uiManager.engine.WindowHost.WindowWidth;
                }
                posX -= pivot.X * measure.X;
                posY -= pivot.Y * measure.Y;
                root.Draw(posX, posY, measure.X, measure.Y);
            }
        }
    }
}