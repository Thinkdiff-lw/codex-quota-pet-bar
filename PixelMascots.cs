using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace CodexQuotaBar
{
    static class PixelMascots
    {
        public sealed class Frame
        {
            public int Ox;
            public int Oy;
            public string[] Rows;
        }

        static readonly Dictionary<char, Color> SharedPalette = new Dictionary<char, Color> {
            { 'k', ColorTranslator.FromHtml("#9c958c") },
            { 'w', ColorTranslator.FromHtml("#fbf8f1") },
            { 'g', ColorTranslator.FromHtml("#a8a194") },
            { 'B', ColorTranslator.FromHtml("#5b8fb9") },
            { 'b', ColorTranslator.FromHtml("#cfe3ee") },
            { 'r', ColorTranslator.FromHtml("#cc4f45") },
            { 'y', ColorTranslator.FromHtml("#e8b64a") },
            { 'h', Color.FromArgb(178, 184, 194) },
            { 'D', ColorTranslator.FromHtml("#6f8ca6") },
            { 'Z', ColorTranslator.FromHtml("#232120") },
            { 'E', ColorTranslator.FromHtml("#d6e8ff") }
        };

        public static readonly Dictionary<char, Color> ClawdPalette = BuildPalette("#d97757", "#bf684c", "#141413", null, null);
        public static readonly Dictionary<char, Color> CatPalette = BuildPalette("#947fd6", "#735eb5", "#141413", null, null);
        public static readonly Dictionary<char, Color> WhalePalette = BuildPalette("#4e6fff", "#3450cf", "#141413", "#e5f0ff", "#a8cbff");

        static Dictionary<char, Color> BuildPalette(string primary, string shade, string eye, string belly, string bellyEdge)
        {
            var p = new Dictionary<char, Color>(SharedPalette);
            p['#'] = ColorTranslator.FromHtml(primary);
            p['s'] = ColorTranslator.FromHtml(shade);
            p['o'] = ColorTranslator.FromHtml(eye);
            if (belly != null) p['U'] = ColorTranslator.FromHtml(belly);
            if (bellyEdge != null) p['T'] = ColorTranslator.FromHtml(bellyEdge);
            return p;
        }

        static Frame F(int ox, int oy, params string[] rows)
        {
            return new Frame { Ox = ox, Oy = oy, Rows = rows };
        }

        static string Rep(char ch, int n) { return new string(ch, n); }

        // Exact 16x10 pixel grammar from RMvdesi/obsidian-prism (dual-mascot-rig.js)
        static readonly Frame ShadowW12 = F(2, 10, "hhhhhhhhhhhh");
        static readonly Frame ClawdBodyStand = F(2, 0, "############", "############", "############", "############", "############", "############", "############", "############");
        static readonly Frame ClawdBodySquash = F(1, 2, ".ssssssssssss.", "##############", "##############", "##############", "##############", "##############", "##############");
        static readonly Frame ClawdBodyFlat = F(2, 7, "ssssssssssss", "############", "############");

        static readonly Frame EyesOpen = F(4, 2, "o......o", "o......o");
        static readonly Frame EyesWide = F(3, 2, "oo......oo", "oo......oo");
        static readonly Frame EyesHappy = F(3, 2, ".o......o.", "o.o....o.o");
        static readonly Frame EyesBlink = F(3, 3, "ss......ss");
        static readonly Frame EyesFlat = F(4, 8, "oo....oo");
        static readonly Frame MouthSmall = F(6, 5, ".ss.");

        static readonly Frame LegsStand = F(2, 8, ".#.#....#.#.", ".#.#....#.#.");
        static readonly Frame LegsCrouch = F(2, 9, ".#.#....#.#.");
        static readonly Frame LegsWalkA = F(2, 8, ".#.s....#.s.", ".#......#...");
        static readonly Frame LegsWalkB = F(2, 8, ".s.#....s.#.", "...#......#.");

        static readonly Frame ClawLStub = F(0, 5, "##", "##");
        static readonly Frame ClawLFlat = F(0, 8, "ss");
        static readonly Frame ClawRStub = F(14, 5, "##", "##");
        static readonly Frame ClawRUp = F(14, -2, "##", "##", ".#");
        static readonly Frame ClawRFlat = F(14, 8, "ss");

        static readonly Frame CatEarsStand = F(2, -1, "#..........#", "##........##");
        static readonly Frame CatEarsLoaf = F(2, 1, "#..........#", "##........##");
        static readonly Frame CatBodyStand = F(2, 1, "############", "############", "############", "############", "############", "############", "############");
        static readonly Frame CatBodyLoaf = F(1, 4, ".ssssssssssss.", "##############", "##############", "##############", "##############", "##############");
        static readonly Frame CatEyesOpen = F(4, 3, "o......o", "o......o");
        static readonly Frame CatEyesBlink = F(3, 4, "ss......ss");
        static readonly Frame CatEyesLoafShut = F(3, 6, "oo......oo");
        static readonly Frame CatTailUp = F(14, 3, ".s", ".#", ".#", "##");
        static readonly Frame CatTailSway = F(14, 3, ".#", ".#", "s#", "#.");
        static readonly Frame CatTailLoaf = F(14, 6, ".#", ".#", "s#");

        static readonly Frame WhaleBodyStand = F(2, 1, ".##########.", "############", "############", "############", "############", "##UUUUUUUU##", "#UUUUUUUUUU#", ".#UUUUUUUU#.", "..TTTTTTTT..");
        static readonly Frame WhaleBodyLoaf = F(2, 4, ".ssssssssss.", "############", "############", "##UUUUUUUU##", "#UUUUUUUUUU#", ".TTTTTTTTTT.");
        static readonly Frame WhalePawsNone = F(0, 6, ".s", "ss");
        static readonly Frame WhalePawsFlap = F(0, 5, "ss", ".s");
        static readonly Frame WhaleTailUp = F(13, 1, "..#..#", "..####", "...##.", "...#..", ".###..", "##s...");
        static readonly Frame WhaleTailSway = F(13, 2, "...#..#", "..####.", "..##...", ".###...", "##s....");
        static readonly Frame WhaleTailLoaf = F(13, 5, "..#.#.", ".###..", "##s...");
        static readonly Frame WhaleEyesLoafShut = F(3, 5, "oo......oo");

        static readonly Frame PropHeart = F(5, -7, ".r.r.", "rrrrr", ".rrr.", "..r..");
        static readonly Frame PropSweat = F(13, -4, ".B.", "BbB", "BbB", ".B.");
        static readonly Frame PropShades = F(3, 2, "ZZZZ..ZZZZ", "ZEZZ..ZEZZ");
        static readonly Frame PropBowlEmpty = F(12, 8, "DgggD", ".DDD.");
        static readonly Frame PropDozeZ0 = F(12, -3, "kkk", ".k.", "kkk");
        static readonly Frame PropDozeZ1 = F(13, -7, "kkkk", "..k.", ".k..", "kkkk");

        public static int HungerTier(double? remaining)
        {
            if (!remaining.HasValue) return 1;
            if (remaining.Value >= 70) return 0; // 饱腹
            if (remaining.Value >= 30) return 1; // 正常
            if (remaining.Value >= 10) return 2; // 好饿预警
            return 3; // 饿晕冷却
        }

        static readonly Dictionary<Color, SolidBrush> BrushCache = new Dictionary<Color, SolidBrush>();
        static SolidBrush CachedBrush(Color col)
        {
            SolidBrush b;
            if (!BrushCache.TryGetValue(col, out b)) { b = new SolidBrush(col); BrushCache[col] = b; }
            return b;
        }

        public static void DrawFrame(Graphics g, float ox, float oy, float px, Dictionary<char, Color> pal, Frame frame, bool flipX = false, GraphicsPath regionPath = null)
        {
            if ((g == null && regionPath == null) || frame == null || frame.Rows == null) return;
            for (int r = 0; r < frame.Rows.Length; r++) {
                string row = frame.Rows[r];
                for (int c = 0; c < row.Length; c++) {
                    char ch = row[c];
                    if (ch == '.') continue;
                    Color col;
                    if (!pal.TryGetValue(ch, out col)) continue;
                    int gx = frame.Ox + c;
                    if (flipX) gx = 15 - gx;
                    float rx = ox + gx * px, ry = oy + (frame.Oy + r) * px;
                    if (regionPath != null) regionPath.AddRectangle(new RectangleF(rx, ry, px, px));
                    if (g != null) g.FillRectangle(CachedBrush(col), rx, ry, px, px);
                }
            }
        }

        public static void DrawClawd(Graphics g, float ox, float oy, float px, int tier, int anim, bool holdingSign, bool walking = false, bool flipX = false, GraphicsPath regionPath = null)
        {
            var pal = ClawdPalette;
            DrawFrame(g, ox, oy, px, pal, ShadowW12, flipX, regionPath);
            if (tier == 3) {
                DrawFrame(g, ox, oy, px, pal, ClawdBodyFlat, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, EyesFlat, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, ClawLFlat, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, ClawRFlat, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, (anim % 2 == 0) ? PropDozeZ0 : PropDozeZ1, false, regionPath);
                return;
            }
            float bobY = (walking && anim % 2 == 1) ? -px * 0.6f : ((tier == 0 && !walking && anim % 4 == 1) ? -px : 0f);
            float y = oy + bobY;
            if (tier == 2 && !holdingSign) {
                DrawFrame(g, ox, y, px, pal, walking ? (anim % 2 == 0 ? LegsWalkA : LegsWalkB) : LegsCrouch, flipX, regionPath);
                DrawFrame(g, ox, y, px, pal, ClawdBodySquash, flipX, regionPath);
                DrawFrame(g, ox, y, px, pal, EyesWide, flipX, regionPath);
                DrawFrame(g, ox, y, px, pal, MouthSmall, flipX, regionPath);
                DrawFrame(g, ox, y + (anim % 2 == 1 ? px : 0f), px, pal, PropSweat, flipX, regionPath);
            } else {
                DrawFrame(g, ox, y, px, pal, walking ? (anim % 2 == 0 ? LegsWalkA : LegsWalkB) : LegsStand, flipX, regionPath);
                DrawFrame(g, ox, y, px, pal, ClawdBodyStand, flipX, regionPath);
                if (tier == 0) {
                    DrawFrame(g, ox, y, px, pal, (anim % 8 == 7) ? EyesBlink : EyesHappy, flipX, regionPath);
                    if (!holdingSign && anim % 6 < 2) DrawFrame(g, ox, y, px, pal, PropHeart, false, regionPath);
                } else if (tier == 2) {
                    DrawFrame(g, ox, y, px, pal, EyesWide, flipX, regionPath);
                    DrawFrame(g, ox, y + (anim % 2 == 1 ? px : 0f), px, pal, PropSweat, flipX, regionPath);
                } else {
                    DrawFrame(g, ox, y, px, pal, (anim % 9 == 8) ? EyesBlink : EyesOpen, flipX, regionPath);
                    DrawFrame(g, ox, y, px, pal, PropShades, flipX, regionPath);
                }
            }
            DrawFrame(g, ox, y, px, pal, ClawLStub, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, holdingSign ? ClawRUp : ClawRStub, flipX && !holdingSign, regionPath);
        }

        public static void DrawCat(Graphics g, float ox, float oy, float px, int tier, int anim, bool walking = false, bool flipX = false, GraphicsPath regionPath = null)
        {
            var pal = CatPalette;
            DrawFrame(g, ox, oy, px, pal, ShadowW12, flipX, regionPath);
            if (tier == 3) {
                DrawFrame(g, ox, oy, px, pal, CatEarsLoaf, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, CatBodyLoaf, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, CatEyesLoafShut, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, CatTailLoaf, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, (anim % 2 == 1) ? PropDozeZ0 : PropDozeZ1, false, regionPath);
                return;
            }
            float bobY = (walking && anim % 2 == 0) ? -px * 0.5f : ((tier == 0 && !walking && anim % 4 == 0) ? -px * 0.5f : 0f);
            float y = oy + bobY;
            DrawFrame(g, ox, y, px, pal, CatEarsStand, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, walking ? (anim % 2 == 0 ? LegsWalkA : LegsWalkB) : LegsStand, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, CatBodyStand, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, (anim % 7 == 6) ? CatEyesBlink : CatEyesOpen, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, (anim % 2 == 0) ? CatTailUp : CatTailSway, flipX, regionPath);
            if (tier == 0 && anim % 6 >= 3) DrawFrame(g, ox, y, px, pal, PropHeart, false, regionPath);
            if (tier == 2) DrawFrame(g, ox, oy, px, pal, PropBowlEmpty, flipX, regionPath);
        }

        public static void DrawWhale(Graphics g, float ox, float oy, float px, int tier, int anim, bool walking = false, bool flipX = false, GraphicsPath regionPath = null)
        {
            var pal = WhalePalette;
            DrawFrame(g, ox, oy, px, pal, ShadowW12, flipX, regionPath);
            if (tier == 3) {
                DrawFrame(g, ox, oy, px, pal, WhaleBodyLoaf, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, WhaleEyesLoafShut, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, WhaleTailLoaf, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, (anim % 2 == 0) ? PropDozeZ0 : PropDozeZ1, false, regionPath);
                return;
            }
            float bobY = (walking && anim % 2 == 1) ? -px * 0.5f : ((tier == 0 && !walking && anim % 4 == 1) ? -px * 0.5f : 0f);
            float y = oy + bobY;
            DrawFrame(g, ox, y, px, pal, WhaleBodyStand, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, (anim % 8 == 5) ? CatEyesBlink : CatEyesOpen, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, (anim % 2 == 0) ? WhalePawsNone : WhalePawsFlap, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, (anim % 2 == 0) ? WhaleTailUp : WhaleTailSway, flipX, regionPath);
        }
    }

    sealed class PetActor
    {
        public int Kind; // 0 = Whale, 1 = Clawd, 2 = Cat
        public float X;
        public float TargetX;
        public bool FacingLeft;
        public bool Walking;
        public int PauseTicks;
        public int AnimOffset;

        public void Step(Random rng, float maxX, bool freezeForSign, bool sleeping)
        {
            if (sleeping || freezeForSign) { Walking = false; return; }
            if (Walking) {
                float dx = TargetX - X;
                float speed = Kind == 0 ? 1.8f : (Kind == 2 ? 2.6f : 2.2f);
                if (Math.Abs(dx) <= speed) {
                    X = TargetX;
                    Walking = false;
                    PauseTicks = rng.Next(8, 26);
                } else {
                    X += Math.Sign(dx) * speed;
                    FacingLeft = dx < 0;
                }
            } else {
                if (PauseTicks > 0) { PauseTicks--; return; }
                float lo = 8f, hi = Math.Max(lo + 10f, maxX);
                TargetX = lo + (float)rng.NextDouble() * (hi - lo);
                FacingLeft = TargetX < X;
                Walking = Math.Abs(TargetX - X) > 6f;
                if (!Walking) PauseTicks = rng.Next(6, 16);
            }
        }
    }

}
