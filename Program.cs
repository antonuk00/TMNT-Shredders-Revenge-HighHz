using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Graphics;
using Paris.Engine.Context;
using Paris.Engine.Data;
using Paris.Engine.Graphics;
using Paris.Engine.Graphics.Animations;
using Paris.Engine.Scene;

namespace TMNT240
{
    internal static class InterpState
    {
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private const int VK_F9 = 0x78;

        internal sealed class Vec2Box
        {
            public Vector2 Value;
            public bool HasValue;
        }

        internal sealed class SpriteMotion
        {
            public Vector2 PrevPos;
            public Vector2 CurrPos;
            public uint LastTickId;
            public bool Initialized;
        }

        public static bool Enabled = true;
        public static float Alpha;
        public static uint SimTickId;
        public static RenderTarget2D UpscaledPostRT;
        public static RenderTarget2D UpscaledDisplayRT;

        public static float ToastTimer;
        public static string ToastText = string.Empty;

        private static bool _f9WasDown;

        private static readonly ConditionalWeakTable<GameCamera2d, Vec2Box> PrevCamPos =
            new ConditionalWeakTable<GameCamera2d, Vec2Box>();

        private static readonly ConditionalWeakTable<AnimatedObject2d, SpriteMotion> SpriteTable =
            new ConditionalWeakTable<AnimatedObject2d, SpriteMotion>();

        public static void PollHotkeys(bool gameActive, float deltaTime)
        {
            if (ToastTimer > 0f)
            {
                ToastTimer = Math.Max(0f, ToastTimer - deltaTime);
            }

            if (!gameActive)
            {
                _f9WasDown = false;
                return;
            }

            bool f9Down = (GetAsyncKeyState(VK_F9) & 0x8000) != 0;
            if (f9Down && !_f9WasDown)
            {
                Enabled = !Enabled;
                ToastText = Enabled ? "SMOOTH HIGH-HZ: ON" : "VANILLA 60HZ MOTION";
                ToastTimer = 2.0f;
            }
            _f9WasDown = f9Down;
        }

        public static void SnapshotCamera(GameCamera2d cam)
        {
            if (cam == null) return;
            Vec2Box box = PrevCamPos.GetOrCreateValue(cam);
            box.Value = cam.Position2D;
            box.HasValue = true;
        }

        public static void ValidateCameraJump(GameCamera2d cam)
        {
            if (cam == null) return;
            Vec2Box box;
            if (PrevCamPos.TryGetValue(cam, out box) && box.HasValue)
            {
                if (Vector2.DistanceSquared(box.Value, cam.Position2D) > 64f * 64f)
                {
                    box.Value = cam.Position2D;
                }
            }
        }

        public static Vector2 GetInterpolatedCameraPos(GameCamera2d cam)
        {
            Vec2Box box;
            if (cam != null && PrevCamPos.TryGetValue(cam, out box) && box.HasValue)
            {
                return Vector2.Lerp(box.Value, cam.Position2D, Alpha);
            }
            return cam != null ? cam.Position2D : Vector2.Zero;
        }

        public static Vector2 GetInterpolatedSpritePos(AnimatedObject2d anim, Vector2 pos)
        {
            SpriteMotion m = SpriteTable.GetOrCreateValue(anim);
            if (!m.Initialized)
            {
                m.PrevPos = pos;
                m.CurrPos = pos;
                m.LastTickId = SimTickId;
                m.Initialized = true;
                return pos;
            }

            if (m.LastTickId != SimTickId)
            {
                uint tickGap = SimTickId - m.LastTickId;
                if (tickGap > 2 || Vector2.DistanceSquared(m.CurrPos, pos) > 48f * 48f)
                {
                    m.PrevPos = pos;
                    m.CurrPos = pos;
                }
                else
                {
                    m.PrevPos = m.CurrPos;
                    m.CurrPos = pos;
                }
                m.LastTickId = SimTickId;
            }
            else
            {
                float distSq = Vector2.DistanceSquared(m.CurrPos, pos);
                if (distSq > 0.0001f)
                {
                    if (distSq <= 16f)
                    {
                        Vector2 delta = Vector2.Lerp(m.PrevPos, m.CurrPos, Alpha) - m.CurrPos;
                        return pos + delta;
                    }
                    return pos;
                }
            }

            if (Vector2.DistanceSquared(m.PrevPos, m.CurrPos) > 0.0001f)
            {
                return Vector2.Lerp(m.PrevPos, m.CurrPos, Alpha);
            }
            return pos;
        }
    }

    internal static class Launcher
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDPIAware();

        private static string CrashLogPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TMNT240_crash.log"); }
        }

        private static void WriteCrashLog(string header, object details)
        {
            try
            {
                File.WriteAllText(
                    CrashLogPath,
                    string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}\r\n{2}\r\n", DateTime.Now, header, details));
            }
            catch
            {
            }
        }

        private static Type FindTypeByShortName(Assembly asm, string shortName)
        {
            if (asm == null) return null;
            try
            {
                foreach (Type t in asm.GetTypes())
                {
                    if (t.Name == shortName) return t;
                }
            }
            catch (ReflectionTypeLoadException ex)
            {
                foreach (Type t in ex.Types)
                {
                    if (t != null && t.Name == shortName) return t;
                }
            }
            return null;
        }

        [STAThread]
        private static void Main(string[] args)
        {
            Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => WriteCrashLog("UNHANDLED EXCEPTION", e.ExceptionObject);

            try
            {
                var harmony = new Harmony("local.tmnt240.release");
                harmony.PatchAll(Assembly.GetExecutingAssembly());

                var forwarded = new List<string>();
                bool hasForceDraw = false;
                bool hasMulti = false;

                if (args != null)
                {
                    foreach (string a in args)
                    {
                        if (string.IsNullOrWhiteSpace(a)) continue;
                        if (a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                        string lower = a.ToLowerInvariant();
                        if (lower == "-forcedraw" || lower == "forcedraw") hasForceDraw = true;
                        if (lower == "-allowmultiinstance" || lower == "allowmultiinstance") hasMulti = true;
                        forwarded.Add(a);
                    }
                }

                if (!hasForceDraw) forwarded.Add("-forcedraw");
                if (!hasMulti) forwarded.Add("-allowmultiinstance");

                string[] finalArgs = forwarded.ToArray();

                Environment.SetEnvironmentVariable("SDL_AUDIO_CHANNELS", "2");
                Type sdlType = AccessTools.TypeByName("SDL2.SDL");
                MethodInfo setHint = sdlType != null
                    ? AccessTools.Method(sdlType, "SDL_SetHint", new Type[] { typeof(string), typeof(string) })
                    : null;
                if (setHint != null) setHint.Invoke(null, new object[] { "SDL_AUDIO_CHANNELS", "2" });

                try { SoundEffect.MasterVolume = SoundEffect.MasterVolume; }
                catch (NoAudioHardwareException) { }

                global::Paris.ParamFlag paramFlag = global::Paris.ParamManager.ParseParams(finalArgs);

                Environment.SetEnvironmentVariable("FNA_GAMEPAD_NUM_GAMEPADS", "6");
                if (paramFlag.HasFlag(global::Paris.ParamFlag.DisableSteamInput))
                {
                    Environment.SetEnvironmentVariable("FNA_NUKE_STEAM_INPUT", "1");
                }

                Type threadingType = FindTypeByShortName(typeof(ContextManager).Assembly, "Threading")
                    ?? FindTypeByShortName(typeof(global::Paris.Paris).Assembly, "Threading");

                if (threadingType != null)
                {
                    MethodInfo ensureUI = threadingType.GetMethod("EnsureUIThread", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (ensureUI != null) ensureUI.Invoke(null, null);
                }

                Assembly tmntAsm = typeof(global::Paris.Paris).Assembly;
                Type loggerType = tmntAsm.GetType("Paris.ParisXnaLogger", false);
                MethodInfo loggerInit = loggerType != null ? AccessTools.Method(loggerType, "Init") : null;
                if (loggerInit != null) loggerInit.Invoke(null, null);

                try { SetProcessDPIAware(); }
                catch { }

                using (var paris = new global::Paris.Paris())
                {
                    if ((paramFlag & global::Paris.ParamFlag.MultiThreadGame) == global::Paris.ParamFlag.None && threadingType != null)
                    {
                        PropertyInfo procProp = threadingType.GetProperty("ProcessorCount", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        FieldInfo procField = threadingType.GetField("ProcessorCount", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        if (procProp != null && procProp.CanWrite) procProp.SetValue(null, 4, null);
                        else if (procField != null) procField.SetValue(null, 4);

                        Type threadEnum = threadingType.GetNestedType("Type", BindingFlags.Public | BindingFlags.NonPublic);
                        MethodInfo setThreadType = threadEnum != null
                            ? threadingType.GetMethod("SetThreadType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, new Type[] { threadEnum }, null)
                            : null;
                        if (setThreadType != null) setThreadType.Invoke(null, new object[] { Enum.Parse(threadEnum, "Main") });
                    }

                    paris.IsFixedTimeStep = false;
                    if ((paramFlag & global::Paris.ParamFlag.DisableVSync) != global::Paris.ParamFlag.None)
                    {
                        Renderer.Singleton.VSync = false;
                    }

                    paris.Run();
                }

                Process.GetCurrentProcess().Kill();
            }
            catch (Exception ex)
            {
                WriteCrashLog("FATAL ERROR", ex);
            }
        }
    }

    // Keep engine unlocked from its forced 60 Hz fixed-timestep resets
    [HarmonyPatch(typeof(Game), "IsFixedTimeStep", MethodType.Setter)]
    internal static class Patch_SetFixedTimeStep
    {
        private static void Prefix(ref bool value)
        {
            value = false;
        }
    }

    [HarmonyPatch(typeof(Game), "SuppressDraw")]
    internal static class Patch_SuppressDraw
    {
        private static bool Prefix()
        {
            return false;
        }
    }

    // Ensure reflection cache scans TMNT.exe when launched via TMNT240.exe
    [HarmonyPatch(typeof(ContextManager), "GetAssemblyList")]
    internal static class Patch_GetAssemblyList
    {
        private static bool Prefix(ref Assembly[] __result)
        {
            __result = new Assembly[]
            {
                typeof(ContextManager).Assembly,
                typeof(global::Paris.Paris).Assembly
            };
            return false;
        }
    }

    // Update sub-frame alpha and poll the F9 toggle hotkey
    [HarmonyPatch(typeof(global::Paris.Paris), "Tick", new Type[] { typeof(float) })]
    internal static class Patch_ParisTick
    {
        private static readonly AccessTools.FieldRef<global::Paris.Paris, float> AccRef =
            AccessTools.FieldRefAccess<global::Paris.Paris, float>("_frameAccumulator");

        private static void Postfix(global::Paris.Paris __instance, float deltaTime)
        {
            InterpState.PollHotkeys(__instance.IsActive, deltaTime);
            float acc = AccRef(__instance);
            InterpState.Alpha = MathHelper.Clamp(acc / global::Paris.Paris.FrameStep, 0f, 1f);
        }
    }

    // Advance 60 Hz simulation counter and snapshot camera positions
    [HarmonyPatch(typeof(ContextManager), "Tick", new Type[] { typeof(float) })]
    internal static class Patch_ContextTick
    {
        private static void Prefix()
        {
            InterpState.SimTickId++;
            Scene2d active = Scene2d.Active;
            if (active != null && active.GameCameras != null)
            {
                for (int i = 0; i < active.GameCameras.Count; i++)
                {
                    InterpState.SnapshotCamera(active.GameCameras[i]);
                }
            }
        }

        private static void Postfix()
        {
            Scene2d active = Scene2d.Active;
            if (active != null && active.GameCameras != null)
            {
                for (int i = 0; i < active.GameCameras.Count; i++)
                {
                    InterpState.ValidateCameraJump(active.GameCameras[i]);
                }
            }
        }
    }

    // Interpolate all in-world animated sprites (turtles, enemies, projectiles, effects)
    [HarmonyPatch(typeof(AnimatedObject2d), "Render", new Type[]
    {
        typeof(Vector2), typeof(float), typeof(int), typeof(int), typeof(int),
        typeof(bool), typeof(bool), typeof(Color), typeof(Vector2?)
    })]
    internal static class Patch_AnimatedObjectRender
    {
        private static void Prefix(AnimatedObject2d __instance, ref Vector2 pos)
        {
            if (!InterpState.Enabled) return;
            Scene2d active = Scene2d.Active;
            if (active == null || active.CurrentCamera == null) return;
            Renderer r = Renderer.Singleton;
            if (r == null || r.CurrentRenderTarget != active.CurrentCamera.RenderTarget) return;

            pos = InterpState.GetInterpolatedSpritePos(__instance, pos);
        }
    }

    // Upscale ContextManager offscreen buffers to native scale and draw the F9 toast banner
    [HarmonyPatch(typeof(ContextManager), "Render", new Type[0])]
    internal static class Patch_ContextRender
    {
        private static readonly FieldInfo PostRTField = AccessTools.Field(typeof(ContextManager), "_postRenderTarget");
        private static readonly FieldInfo DisplayRTField = AccessTools.Field(typeof(ContextManager), "_displayRenderTarget");
        private static readonly FieldInfo ViewportField = AccessTools.Field(typeof(ContextManager), "_contextRenderViewport");

        private static void Prefix(ContextManager __instance)
        {
            if (__instance.EditorMode) return;
            Renderer renderer = Renderer.Singleton;
            if (renderer == null || renderer.GraphicsDevice == null) return;

            float scale = Math.Max(1f, renderer.TotalScale);
            Vector2 gameRes = EngineSettings.Singleton.GameResolution;
            int w = Math.Max(1, (int)Math.Round(gameRes.X * scale));
            int h = Math.Max(1, (int)Math.Round(gameRes.Y * scale));

            RenderTarget2D postRT = (RenderTarget2D)PostRTField.GetValue(null);
            RenderTarget2D displayRT = (RenderTarget2D)DisplayRTField.GetValue(null);

            if (postRT == null || postRT.Width != w || postRT.Height != h)
            {
                if (postRT != null) postRT.Dispose();
                postRT = new RenderTarget2D(renderer.GraphicsDevice, w, h, false, SurfaceFormat.Color, DepthFormat.Depth24, 0, RenderTargetUsage.PreserveContents);
                PostRTField.SetValue(null, postRT);
                InterpState.UpscaledPostRT = postRT;
            }

            if (displayRT == null || displayRT.Width != w || displayRT.Height != h)
            {
                if (displayRT != null) displayRT.Dispose();
                displayRT = new RenderTarget2D(renderer.GraphicsDevice, w, h, false, SurfaceFormat.Color, DepthFormat.Depth24, 0, RenderTargetUsage.PreserveContents);
                DisplayRTField.SetValue(null, displayRT);
                InterpState.UpscaledDisplayRT = displayRT;
            }

            ViewportField.SetValue(null, new Viewport(0, 0, w, h));
        }

        private static void Postfix()
        {
            if (InterpState.ToastTimer <= 0f) return;
            try
            {
                Renderer r = Renderer.Singleton;
                if (r != null && r.DebugFontID >= 0)
                {
                    Color fg = InterpState.Enabled ? Color.LimeGreen : Color.Orange;
                    Vector2 pos = new Vector2(EngineSettings.Singleton.GameResolution.X * 0.5f, 10f);
                    r.DrawTextAligned(r.DebugFontID, pos, InterpState.ToastText, fg, Color.Black, Renderer.Alignment.Centered);
                }
            }
            catch
            {
            }
        }
    }

    // Upscale each camera's RenderTarget and Viewport while preserving 480x270 logical projection
    [HarmonyPatch(typeof(GameCamera2d), "StartRender", new Type[] { typeof(int) })]
    internal static class Patch_CameraStartRender
    {
        private static readonly MethodInfo SetRT = AccessTools.PropertySetter(typeof(GameCamera2d), "RenderTarget");
        private static readonly MethodInfo SetVP = AccessTools.PropertySetter(typeof(GameCamera2d), "RenderViewport");
        private static readonly MethodInfo SetProj = AccessTools.PropertySetter(typeof(GameCamera2d), "RenderProjection");

        private static bool Prefix(GameCamera2d __instance)
        {
            Renderer renderer = Renderer.Singleton;
            if (renderer == null || renderer.GraphicsDevice == null) return true;

            float scale = Math.Max(1f, renderer.TotalScale);
            Vector2 logicalSize = __instance.Size / __instance.Zoom;
            int w = Math.Max(1, (int)Math.Round(logicalSize.X * scale));
            int h = Math.Max(1, (int)Math.Round(logicalSize.Y * scale));

            if (__instance.RenderTarget == null || __instance.RenderTarget.Width != w || __instance.RenderTarget.Height != h)
            {
                if (__instance.RenderTarget != null) __instance.RenderTarget.Dispose();
                var rt = new RenderTarget2D(renderer.GraphicsDevice, w, h, false, SurfaceFormat.Color, DepthFormat.Depth24, 0, RenderTargetUsage.PreserveContents);
                var vp = new Viewport(0, 0, w, h);
                var proj = Matrix.CreateOrthographicOffCenter(0f, logicalSize.X, logicalSize.Y, 0f, 0f, 1f) * Matrix.CreateScale(1f, 1f, -1f);

                SetRT.Invoke(__instance, new object[] { rt });
                SetVP.Invoke(__instance, new object[] { vp });
                SetProj.Invoke(__instance, new object[] { proj });
            }
            return false;
        }
    }

    // Keep Scene2d HUD and wipe-transition RenderTargets matched to native scale
    [HarmonyPatch(typeof(Scene2d), "Render", new Type[0])]
    internal static class Patch_SceneRender
    {
        private static readonly FieldInfo HudViewsField = AccessTools.Field(typeof(Scene2d), "_hudViews");
        private static readonly FieldInfo WipeViewsField = AccessTools.Field(typeof(Scene2d), "_wipeTransitionViews");

        private static void ResizeTargetList(IList<RenderTarget2D> list, GraphicsDevice gd, int w, int h)
        {
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                RenderTarget2D rt = list[i];
                if (rt != null && (rt.Width != w || rt.Height != h))
                {
                    rt.Dispose();
                    list[i] = new RenderTarget2D(gd, w, h, false, SurfaceFormat.Color, DepthFormat.Depth24, 0, RenderTargetUsage.PreserveContents);
                }
            }
        }

        private static void Prefix(Scene2d __instance)
        {
            Renderer renderer = Renderer.Singleton;
            if (renderer == null || renderer.GraphicsDevice == null || __instance.GameCameras == null) return;

            float scale = Math.Max(1f, renderer.TotalScale);
            Vector2 gameRes = EngineSettings.Singleton.GameResolution;
            int w = Math.Max(1, (int)Math.Round(gameRes.X * scale));
            int h = Math.Max(1, (int)Math.Round(gameRes.Y * scale));

            ResizeTargetList(HudViewsField.GetValue(null) as IList<RenderTarget2D>, renderer.GraphicsDevice, w, h);
            ResizeTargetList(WipeViewsField.GetValue(null) as IList<RenderTarget2D>, renderer.GraphicsDevice, w, h);
        }
    }

    // Sub-pixel floating-point draw when enabled; authentic integer-snapped draw when toggled OFF via F9
    [HarmonyPatch(typeof(Renderer), "DrawTexture", new Type[]
    {
        typeof(Texture2D), typeof(Vector2), typeof(Vector2), typeof(Vector2), typeof(Vector2),
        typeof(float), typeof(Vector2), typeof(SpriteEffects), typeof(Color), typeof(float)
    })]
    internal static class Patch_DrawTexture
    {
        private static bool Prefix(
            Renderer __instance,
            Texture2D texture,
            Vector2 sourceTopLeftCorner,
            Vector2 sourceSize,
            Vector2 destTopLeftCorner,
            Vector2 destSize,
            float rotation,
            Vector2 origin,
            SpriteEffects effects,
            Color color,
            float priority)
        {
            if (texture == null) return false;

            if (sourceSize == Vector2.Zero)
            {
                sourceSize.X = (float)texture.Width;
                sourceSize.Y = (float)texture.Height;
            }

            Vector2 vector = destTopLeftCorner + __instance.Offset;
            if (!InterpState.Enabled)
            {
                vector.X = (float)Math.Round((double)vector.X);
                vector.Y = (float)Math.Round((double)vector.Y);
            }

            if (destSize == Vector2.Zero)
            {
                if (texture == InterpState.UpscaledDisplayRT || texture == InterpState.UpscaledPostRT)
                {
                    destSize = EngineSettings.Singleton.GameResolution;
                }
                else
                {
                    destSize.X = (float)texture.Width;
                    destSize.Y = (float)texture.Height;
                }
            }

            Color color2 = color;
            if (__instance.ForcedTint != null)
            {
                Color value = __instance.ForcedTint.Value;
                color2 = new Color((int)value.R, (int)value.G, (int)value.B, (int)color2.A);
            }

            float alpha = (float)color2.A / 255f;
            if (alpha == 0f) return false;
            if (alpha != 1f) color2 *= alpha;

            Rectangle srcRect = new Rectangle(
                (int)sourceTopLeftCorner.X,
                (int)sourceTopLeftCorner.Y,
                (int)sourceSize.X,
                (int)sourceSize.Y);

            if (sourceSize.X > 0f && sourceSize.Y > 0f && destSize.X > 0f && destSize.Y > 0f)
            {
                Vector2 drawScale = new Vector2(destSize.X / sourceSize.X, destSize.Y / sourceSize.Y);
                __instance.SpriteBatch.Draw(texture, vector, new Rectangle?(srcRect), color2, rotation, origin, drawScale, effects, priority);
            }
            else
            {
                __instance.SpriteBatch.Draw(
                    texture,
                    new Rectangle((int)Math.Round((double)vector.X), (int)Math.Round((double)vector.Y), (int)destSize.X, (int)destSize.Y),
                    new Rectangle?(srcRect),
                    color2,
                    rotation,
                    origin,
                    effects,
                    priority);
            }
            return false;
        }
    }

    // Inject sub-pixel interpolated camera coordinates into the playfield Begin() pass
    [HarmonyPatch(typeof(Renderer), "Begin", new Type[]
    {
        typeof(bool), typeof(Vector2), typeof(Viewport), typeof(float), typeof(bool), typeof(Effect)
    })]
    internal static class Patch_RendererBegin
    {
        private static void Prefix(Renderer __instance, bool clear, ref Vector2 pos, bool depthEnabled)
        {
            if (!InterpState.Enabled || !clear || !depthEnabled) return;
            Scene2d active = Scene2d.Active;
            if (active == null || active.CurrentCamera == null) return;
            GameCamera2d cam = active.CurrentCamera;
            if (__instance.CurrentRenderTarget != cam.RenderTarget) return;

            pos = -InterpState.GetInterpolatedCameraPos(cam);
        }
    }

    // Remove Math.Truncate pixel snapping from Renderer.CalculateRenderMatrix when enabled
    [HarmonyPatch(typeof(Renderer), "CalculateRenderMatrix", new Type[] { typeof(Vector2), typeof(float), typeof(float) })]
    internal static class Patch_CalculateRenderMatrix
    {
        private static bool Prefix(Renderer __instance, Vector2 pos, float scaleX, float scaleY, ref Matrix __result)
        {
            if (!InterpState.Enabled) return true;

            float rad = MathHelper.ToRadians(__instance.Angle);
            Vector2 screenSize = __instance.ScreenSize;
            if (__instance.GraphicsDevice.Viewport.Width > 0)
            {
                screenSize = new Vector2((float)__instance.GraphicsDevice.Viewport.Width, (float)__instance.GraphicsDevice.Viewport.Height);
            }
            Vector2 half = screenSize / 2f;
            Vector2 finalPos = new Vector2(
                (__instance.Position.X + pos.X + half.X) * scaleX,
                (__instance.Position.Y + pos.Y + half.Y) * scaleY);

            __result = Matrix.CreateTranslation(-half.X, -half.Y, 0f)
                * Matrix.CreateScale(scaleX, scaleY, 1f)
                * Matrix.CreateRotationZ(rad)
                * Matrix.CreateTranslation(finalPos.X, finalPos.Y, 0f);
            return false;
        }
    }
}
