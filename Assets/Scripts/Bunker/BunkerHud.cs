using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Bunker
{
    /// Draws one level of the maze as a small picture: rooms, walls, doorways, stairs, the squads' start
    /// rooms and the blast door. Shown big for 10 seconds before the match, then in the corner all match
    /// (tap it to see all three levels again).
    public static class MapPreview
    {
        const int Px = 40, Wall = 4;

        /// Where a point of the bunker falls on a level's map picture, 0..1 across and up (north is up).
        public static Vector2 ToUv(Vector3 world)
        {
            int size = MazeLayout.Size * Px + Wall;
            float u = (world.x / MazeLayout.Cell + MazeLayout.Size * 0.5f) * Px + Wall * 0.5f;
            float v = (world.z / MazeLayout.Cell + MazeLayout.Size * 0.5f) * Px + Wall * 0.5f;
            return new Vector2(Mathf.Clamp01(u / size), Mathf.Clamp01(v / size));
        }

        public static Texture2D Make(MazeLayout m, int level, int mySquad)
        {
            int n = MazeLayout.Size, size = n * Px + Wall;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "map L" + (level + 1) };
            var px = new Color32[size * size];
            Color32 bg = new Color32(12, 14, 16, 235), floor = new Color32(70, 74, 72, 255), wall = new Color32(225, 228, 222, 255);
            Color32 stairUp = new Color32(255, 210, 90, 255), stairDown = new Color32(140, 120, 70, 255), exit = new Color32(60, 255, 110, 255);
            for (int i = 0; i < px.Length; i++) px[i] = bg;
            void Rect(int x0, int y0, int x1, int y1, Color32 c)
            {
                for (int y = Mathf.Max(0, y0); y < Mathf.Min(size, y1); y++)
                    for (int x = Mathf.Max(0, x0); x < Mathf.Min(size, x1); x++) px[y * size + x] = c;
            }
            for (int x = 0; x < n; x++)
                for (int y = 0; y < n; y++) Rect(x * Px + Wall, y * Px + Wall, (x + 1) * Px, (y + 1) * Px, floor);
            int doorPx = Mathf.RoundToInt(MazeLayout.DoorWidth / MazeLayout.Cell * Px);
            int OffPx(float off) => Mathf.RoundToInt((0.5f + off / MazeLayout.Cell) * Px);
            // walls on the east/west lines, then north/south
            for (int bx = 0; bx <= n; bx++)
                for (int y = 0; y < n; y++)
                {
                    Link link = (bx == 0 || bx == n) ? Link.Wall : m.east[level, bx - 1, y];
                    int x0 = bx * Px, y0 = y * Px;
                    if (link == Link.Open) { Rect(x0, y0 + Wall, x0 + Wall, y0 + Px, floor); continue; }
                    Rect(x0, y0, x0 + Wall, y0 + Px + Wall, wall);
                    int doorOff = OffPx(m.eastOff[level, Mathf.Max(0, bx - 1), y]);
                    if (link == Link.Door) Rect(x0, y0 + doorOff - doorPx / 2 + Wall / 2, x0 + Wall, y0 + doorOff + doorPx / 2 + Wall / 2, floor);
                }
            for (int by = 0; by <= n; by++)
                for (int x = 0; x < n; x++)
                {
                    Link link = (by == 0 || by == n) ? Link.Wall : m.north[level, x, by - 1];
                    int x0 = x * Px, y0 = by * Px;
                    if (link == Link.Open) { Rect(x0 + Wall, y0, x0 + Px, y0 + Wall, floor); continue; }
                    Rect(x0, y0, x0 + Px + Wall, y0 + Wall, wall);
                    int doorOff = OffPx(m.northOff[level, x, Mathf.Max(0, by - 1)]);
                    if (link == Link.Door) Rect(x0 + doorOff - doorPx / 2 + Wall / 2, y0, x0 + doorOff + doorPx / 2 + Wall / 2, y0 + Wall, floor);
                }
            // stairs: a bright ramp where it goes up from this level, a dim one where it arrives from below
            foreach (var s in m.stairs)
            {
                bool up = s.bottom.l == level, down = s.Top.l == level;
                if (!up && !down) continue;
                int cx = s.bottom.x * Px + Px / 2 + Wall / 2, cy = s.bottom.y * Px + Px / 2 + Wall / 2;
                var col = up ? stairUp : stairDown;
                for (int k = 0; k < 6; k++)
                {
                    int sx = cx - s.dir * 15 + s.dir * k * 5;
                    Rect(Mathf.Min(sx, sx + s.dir * 4), cy - 6, Mathf.Max(sx, sx + s.dir * 4) + 1, cy + 6, col);
                }
                if (up)
                {
                    // an arrow head pointing the way up
                    int tip = cx + s.dir * 16;
                    for (int k = 0; k < 6; k++) Rect(tip - s.dir * k - 1, cy - k, tip - s.dir * k + 1, cy + k + 1, col);
                }
            }
            // start rooms
            for (int q = 0; q < MazeLayout.Squads; q++)
            {
                var st = m.starts[q];
                if (st.l != level) continue;
                Color c = BunkerMatch.SquadColors[q];
                c = Color.Lerp(c, new Color(c.r * 0.6f, c.g * 0.6f, c.b, 1f), 0.5f);
                int x0 = st.x * Px + 12, y0 = st.y * Px + 12;
                if (q == mySquad) Rect(x0 - 4, y0 - 4, x0 + Px - 16, y0 + Px - 16, new Color32(255, 255, 255, 255));
                Rect(x0, y0, x0 + Px - 24, y0 + Px - 24, c);
            }
            // the blast door
            if (m.exitCell.l == level)
            {
                var e = m.exitCell;
                int x0 = e.x * Px, y0 = e.y * Px;
                int mid = Px / 2 + Wall / 2;
                switch (m.exitSide)
                {
                    case 0: Rect(x0 + Px - 6, y0 + mid - 10, x0 + Px + Wall + 4, y0 + mid + 10, exit); break;
                    case 1: Rect(x0 + mid - 10, y0 + Px - 6, x0 + mid + 10, y0 + Px + Wall + 4, exit); break;
                    case 2: Rect(x0 - 4, y0 + mid - 10, x0 + Wall + 6, y0 + mid + 10, exit); break;
                    default: Rect(x0 + mid - 10, y0 - 4, x0 + mid + 10, y0 + Wall + 6, exit); break;
                }
                Rect(x0 + mid - 7, y0 + mid - 7, x0 + mid + 7, y0 + mid + 7, exit);
            }
            tex.SetPixels32(px);
            tex.Apply(false, false);
            return tex;
        }
    }

    /// The bunker's extra screens: the 10-second map, the map in the corner (with enemy footsteps you can hear),
    /// what the bots are thinking (BRAINS), the result, and the tints for water, gas and very low health.
    public class BunkerHud : MonoBehaviour
    {
        BunkerMatch match;
        Soldier me;
        Hud hud;
        Font font;
        Sprite square;
        RectTransform root, preview, results;
        Text countdown, resultTitle, resultLine, resultTable, previewTitle;
        // the map in the corner
        RectTransform safe, mini, miniArrow;
        RawImage miniMap;
        readonly Texture2D[] levelMaps = new Texture2D[MazeLayout.Levels];
        readonly RectTransform[] hereMarks = new RectTransform[MazeLayout.Levels];
        int miniLevel = -1;
        bool mapOpen;
        Sprite dotSprite, arrowSprite;
        const float MiniSize = 330f, StepShowSeconds = 1.6f;
        // enemy footsteps you could hear, shown on the corner map for a moment
        struct Blip { public Vector3 pos; public float time; }
        readonly List<Blip> blips = new List<Blip>();
        readonly List<Image> blipDots = new List<Image>();
        int heardId = -1;
        Image tint;
        readonly List<Text> labels = new List<Text>();
        AudioSource breath;
        GameObject swapBtn;
        Text orderText;
        Image orderImg;
        Text swapText;
        GunCase swapCase;

        public static BunkerHud Create(BunkerMatch m, Soldier me)
        {
            var go = new GameObject("Bunker HUD");
            var h = go.AddComponent<BunkerHud>();
            h.match = m;
            h.me = me;
            h.Build();
            return h;
        }

        void Build()
        {
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            square = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
            var cg = new GameObject("Canvas");
            cg.transform.SetParent(transform);
            var canvas = cg.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 5;
            var scaler = cg.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 1f;
            cg.AddComponent<GraphicRaycaster>();
            root = (RectTransform)cg.transform;
            // the safe area keeps the map away from the camera hole and rounded corners
            safe = (RectTransform)new GameObject("Safe", typeof(RectTransform)).transform;
            safe.SetParent(root, false);
            var sa = Screen.safeArea;
            safe.anchorMin = new Vector2(sa.xMin / Screen.width, sa.yMin / Screen.height);
            safe.anchorMax = new Vector2(sa.xMax / Screen.width, sa.yMax / Screen.height);
            safe.offsetMin = safe.offsetMax = Vector2.zero;
            dotSprite = Shape(false);
            arrowSprite = Shape(true);

            tint = Img(root, new Color(0, 0, 0, 0));
            Fill(tint.rectTransform);
            tint.raycastTarget = false;

            for (int i = 0; i < 12; i++)
            {
                var t = Label(root, "", 22, Vector2.zero, Color.white, TextAnchor.LowerCenter);
                t.rectTransform.sizeDelta = new Vector2(520, 110);
                t.rectTransform.anchorMin = t.rectTransform.anchorMax = Vector2.zero;
                t.gameObject.SetActive(false);
                labels.Add(t);
            }

            BuildPreview();
            if (me != null) BuildMiniMap();
            if (me != null)
            {
                var b = Btn(root, "SWAP", new Vector2(-330, -330), new Color(0.85f, 0.65f, 0.2f, 0.85f), () => { if (swapCase != null) swapCase.Swap(me); });
                swapBtn = b.gameObject;
                swapText = b.GetComponentInChildren<Text>();
                ((RectTransform)swapBtn.transform).sizeDelta = new Vector2(360, 90);
                swapText.fontSize = 30;
                swapBtn.SetActive(false);
                // an order for your two teammates
                var o = Btn(root, "SQUAD: OWN WAY", new Vector2(-520, 470), new Color(0.3f, 0.45f, 0.6f, 0.6f), () => match.squadFollow = !match.squadFollow);
                ((RectTransform)o.transform).sizeDelta = new Vector2(300, 70);
                orderText = o.GetComponentInChildren<Text>();
                orderText.fontSize = 26;
                orderImg = o.GetComponent<Image>();
                breath = gameObject.AddComponent<AudioSource>();
                breath.clip = SoundSynth.Breath;
                breath.loop = true;
                breath.volume = 0f;
                breath.Play();
            }
        }

        void BuildPreview()
        {
            preview = Img(root, new Color(0.02f, 0.025f, 0.03f, 0.93f)).rectTransform;
            Fill(preview);
            // during the match the big map is opened from the corner map; tap anywhere to close it
            var close = preview.gameObject.AddComponent<Button>();
            close.transition = Selectable.Transition.None;
            close.onClick.AddListener(() => { if (match.phase == BunkerMatch.Phase.Playing) mapOpen = false; });
            int mySquad = me != null ? me.team : 0;
            string[] names = { "LEVEL 1  (you start here)", "LEVEL 2  (the key is here somewhere)", "LEVEL 3  (blast door)" };
            for (int l = 0; l < MazeLayout.Levels; l++)
            {
                var go = new GameObject("map " + l, typeof(RectTransform));
                go.transform.SetParent(preview, false);
                var raw = go.AddComponent<RawImage>();
                raw.texture = levelMaps[l] = MapPreview.Make(match.layout, l, mySquad);
                raw.raycastTarget = false;
                var rt = raw.rectTransform;
                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(540, 540);
                rt.anchoredPosition = new Vector2((l - 1) * 590, -20);
                var t = Label(preview, names[l], 30, new Vector2((l - 1) * 590, 290), new Color(1f, 0.9f, 0.7f), TextAnchor.MiddleCenter);
                t.rectTransform.sizeDelta = new Vector2(580, 44);
                // "you are here", shown during the match on your level
                var here = new GameObject("you", typeof(RectTransform));
                here.transform.SetParent(rt, false);
                var hi = here.AddComponent<Image>();
                hi.sprite = arrowSprite;
                hi.color = new Color(1f, 1f, 1f, 1f);
                hi.raycastTarget = false;
                hereMarks[l] = hi.rectTransform;
                hereMarks[l].anchorMin = hereMarks[l].anchorMax = Vector2.zero;
                hereMarks[l].sizeDelta = new Vector2(30, 30);
                here.SetActive(false);
            }
            previewTitle = Label(preview, "MEMORISE THE MAP", 56, new Vector2(0, 420), new Color(1f, 0.85f, 0.55f), TextAnchor.MiddleCenter);
            previewTitle.rectTransform.sizeDelta = new Vector2(1600, 80);
            countdown = Label(preview, "10", 64, new Vector2(0, 350), Color.white, TextAnchor.MiddleCenter);
            var legend = Label(preview, "White outline: your squad.  Yellow ramps: stairs up.  Green: the blast door.  The key isn't shown.\nThe map of your level stays in the corner during the match: tap it to see all three. The water rises from minute 4.", 26, new Vector2(0, -350), new Color(1, 1, 1, 0.85f), TextAnchor.MiddleCenter);
            legend.rectTransform.sizeDelta = new Vector2(1800, 90);
        }

        /// The map of the level you're on, in the top-right corner, with you as an arrow and red marks
        /// where enemy footsteps you could hear came from.
        void BuildMiniMap()
        {
            var frame = Img(safe, new Color(0f, 0f, 0f, 0.35f)).rectTransform;
            frame.anchorMin = frame.anchorMax = new Vector2(1f, 1f);
            frame.pivot = new Vector2(1f, 1f);
            frame.anchoredPosition = new Vector2(-24f, -24f);
            frame.sizeDelta = Vector2.one * (MiniSize + 8f);
            frame.GetComponent<Image>().raycastTarget = false;
            mini = frame;
            var go = new GameObject("corner map", typeof(RectTransform));
            go.transform.SetParent(frame, false);
            miniMap = go.AddComponent<RawImage>();
            miniMap.color = new Color(1f, 1f, 1f, 0.85f);
            var rt = miniMap.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = Vector2.one * MiniSize;
            var open = go.AddComponent<Button>();
            open.transition = Selectable.Transition.None;
            open.onClick.AddListener(() => { if (match.phase == BunkerMatch.Phase.Playing) mapOpen = true; });
            var lvl = Label(frame, "", 22, Vector2.zero, new Color(1f, 0.9f, 0.7f), TextAnchor.UpperLeft);
            lvl.name = "level";
            lvl.rectTransform.anchorMin = lvl.rectTransform.anchorMax = new Vector2(0f, 0f);
            lvl.rectTransform.pivot = new Vector2(0f, 1f);
            lvl.rectTransform.anchoredPosition = new Vector2(6f, -4f);
            lvl.rectTransform.sizeDelta = new Vector2(MiniSize, 30f);
            var a = new GameObject("you", typeof(RectTransform));
            a.transform.SetParent(rt, false);
            var ai = a.AddComponent<Image>();
            ai.sprite = arrowSprite;
            ai.color = Color.white;
            ai.raycastTarget = false;
            miniArrow = ai.rectTransform;
            miniArrow.anchorMin = miniArrow.anchorMax = Vector2.zero;
            miniArrow.sizeDelta = new Vector2(24f, 24f);
            mini.gameObject.SetActive(false);
        }

        void MiniMap()
        {
            if (mini == null) return;
            bool playing = match.phase == BunkerMatch.Phase.Playing;
            mini.gameObject.SetActive(playing && !mapOpen);
            if (!playing) { mapOpen = false; heardId = -1; }
            var cam = Camera.main;
            Vector3 at = !me.Dead ? me.transform.position : cam != null ? cam.transform.position - Vector3.up : me.transform.position;
            int level = BunkerMatch.LevelOf(at.y);
            float yaw = !me.Dead ? me.aimYaw : cam != null ? cam.transform.eulerAngles.y : 0f;
            for (int l = 0; l < hereMarks.Length; l++)
            {
                if (hereMarks[l] == null) continue;
                bool show = playing && l == level;
                hereMarks[l].gameObject.SetActive(show);
                if (show)
                {
                    hereMarks[l].anchoredPosition = MapPreview.ToUv(at) * 540f;
                    hereMarks[l].localEulerAngles = new Vector3(0, 0, -yaw);
                }
            }
            if (!playing) return;
            if (level != miniLevel)
            {
                miniLevel = level;
                miniMap.texture = levelMaps[level];
                mini.Find("level").GetComponent<Text>().text = "LEVEL " + (level + 1);
                blips.Clear();
            }
            miniArrow.anchoredPosition = MapPreview.ToUv(at) * MiniSize;
            miniArrow.localEulerAngles = new Vector3(0, 0, -yaw);

            // enemy footsteps: any enemy step on your level close enough for you to hear it
            if (heardId < 0) heardId = SoundBus.Latest;
            heardId = SoundBus.Since(heardId, e =>
            {
                if (me.Dead || e.source == null || e.source.team == me.team) return;
                if (e.kind != SoundKind.Step && e.kind != SoundKind.Splash) return;
                if (BunkerMatch.LevelOf(e.pos.y) != level) return;
                Vector3 d = e.pos - me.transform.position;
                d.y = 0f;
                if (d.magnitude > e.radius) return;
                blips.Add(new Blip { pos = e.pos, time = e.time });
            });
            blips.RemoveAll(b => Time.time - b.time > StepShowSeconds);
            while (blipDots.Count < blips.Count)
            {
                var g = new GameObject("step", typeof(RectTransform));
                g.transform.SetParent(miniMap.rectTransform, false);
                var im = g.AddComponent<Image>();
                im.sprite = dotSprite;
                im.raycastTarget = false;
                im.rectTransform.anchorMin = im.rectTransform.anchorMax = Vector2.zero;
                im.rectTransform.sizeDelta = new Vector2(16f, 16f);
                blipDots.Add(im);
            }
            for (int i = 0; i < blipDots.Count; i++)
            {
                bool on = i < blips.Count;
                blipDots[i].gameObject.SetActive(on);
                if (!on) continue;
                float age = (Time.time - blips[i].time) / StepShowSeconds;
                blipDots[i].color = new Color(1f, 0.2f, 0.15f, 1f - age);
                blipDots[i].rectTransform.anchoredPosition = MapPreview.ToUv(blips[i].pos) * MiniSize;
            }
            miniArrow.SetAsLastSibling();
        }

        /// A small white dot, or an arrow pointing up, drawn in code.
        static Sprite Shape(bool arrow)
        {
            const int n = 32;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float fx = (x + 0.5f) / n - 0.5f, fy = (y + 0.5f) / n - 0.5f;
                    bool inside;
                    if (arrow)
                    {
                        // a chevron: wide at the bottom, a point at the top
                        float half = Mathf.Lerp(0.42f, 0f, (fy + 0.42f) / 0.84f);
                        inside = fy > -0.42f && fy < 0.42f && Mathf.Abs(fx) < half && !(fy < -0.15f && Mathf.Abs(fx) < (-0.15f - fy) * 0.9f);
                    }
                    else inside = fx * fx + fy * fy < 0.2f;
                    px[y * n + x] = inside ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
                }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f));
        }

        void BuildResults()
        {
            results = Img(root, new Color(0.02f, 0.025f, 0.03f, 0.88f)).rectTransform;
            Fill(results);
            resultTitle = Label(results, match.resultTitle, 84, new Vector2(0, 360), new Color(1f, 0.85f, 0.55f), TextAnchor.MiddleCenter);
            resultTitle.rectTransform.sizeDelta = new Vector2(1700, 110);
            resultLine = Label(results, match.resultLine, 36, new Vector2(0, 270), Color.white, TextAnchor.MiddleCenter);
            resultLine.rectTransform.sizeDelta = new Vector2(1700, 60);
            // who was who: every bot's personality, so you can see why they played the way they did
            var sb = new System.Text.StringBuilder();
            foreach (var s in Game.I.soldiers)
            {
                var b = s.GetComponent<BunkerBot>();
                string who = b != null ? $"{b.p.archetype} ({b.p.TierName}): {b.p.Summary()}" : "you";
                sb.AppendLine($"<color={BunkerMatch.SquadHex[s.team]}>{s.callsign}</color>   {who}   kills {s.kills}{(s.Dead ? "   down" : "")}");
            }
            resultTable = Label(results, sb.ToString(), 24, new Vector2(0, -60), new Color(1, 1, 1, 0.9f), TextAnchor.UpperCenter);
            resultTable.rectTransform.sizeDelta = new Vector2(1700, 480);
            Btn(results, "PLAY AGAIN", new Vector2(-230, -420), new Color(0.2f, 0.55f, 0.3f, 0.95f), () => Game.LoadBunker(true));
            Btn(results, "MENU", new Vector2(230, -420), new Color(0.3f, 0.32f, 0.36f, 0.95f), () => Game.LoadBunker(false));
        }

        void Update()
        {
            if (match == null) return;
            bool before = match.phase == BunkerMatch.Phase.Preview;
            preview.gameObject.SetActive(me != null && (before || (mapOpen && match.phase == BunkerMatch.Phase.Playing)));
            countdown.gameObject.SetActive(before);
            previewTitle.text = before ? "MEMORISE THE MAP" : "MAP  (tap anywhere to close)";
            if (before) countdown.text = Mathf.CeilToInt(match.PreviewLeft).ToString();
            if (me != null) MiniMap();
            if (match.phase == BunkerMatch.Phase.Over && results == null && me != null) BuildResults();
            if (hud == null && me != null) hud = FindAnyObjectByType<Hud>();
            Labels();
            Tints();
            SwapPrompt();
        }

        void Labels()
        {
            bool on = hud != null && hud.Brains && match.phase != BunkerMatch.Phase.Over;
            var cam = Camera.main;
            int used = 0;
            if (on && cam != null)
            {
                foreach (var s in Game.I.soldiers)
                {
                    if (used >= labels.Count) break;
                    if (s.Dead || s.isPlayer) continue;
                    var b = s.GetComponent<BunkerBot>();
                    if (b == null) continue;
                    Vector3 head = s.transform.position + Vector3.up * 2.1f;
                    Vector3 sp = cam.WorldToScreenPoint(head);
                    float dist = Vector3.Distance(cam.transform.position, head);
                    if (sp.z < 0.5f || dist > 30f || BunkerMatch.LevelOf(s.transform.position.y) != BunkerMatch.LevelOf(cam.transform.position.y - 1f)) continue;
                    var t = labels[used++];
                    t.gameObject.SetActive(true);
                    float scale = 1080f / Screen.height;
                    t.rectTransform.anchoredPosition = new Vector2(sp.x * scale, sp.y * scale);
                    t.fontSize = dist < 12f ? 22 : 18;
                    t.text = $"<b><color={BunkerMatch.SquadHex[s.team]}>{s.callsign}</color></b>  <size=16>{b.p.archetype}, {b.p.TierName}, knows {b.knownMap * 100f:0}% of the map</size>\n<i>{b.thought}</i>";
                }
            }
            for (int i = used; i < labels.Count; i++) labels[i].gameObject.SetActive(false);
        }

        void SwapPrompt()
        {
            if (orderText != null)
            {
                orderText.text = match.squadFollow ? "SQUAD: FOLLOW ME" : "SQUAD: OWN WAY";
                orderImg.color = match.squadFollow ? new Color(0.3f, 0.6f, 0.9f, 0.85f) : new Color(0.3f, 0.45f, 0.6f, 0.6f);
                orderImg.gameObject.SetActive(match.phase == BunkerMatch.Phase.Playing && !me.Dead);
            }
            if (me == null || swapBtn == null) return;
            swapCase = null;
            if (!me.Dead && match.Running)
                foreach (var g in match.world.guns)
                    if (g.kind != me.gunKind && g.Near(me)) { swapCase = g; break; }
            swapBtn.SetActive(swapCase != null);
            if (swapCase != null)
            {
                swapText.text = $"TAKE THE {Soldier.Stats(swapCase.kind).name}";
#if UNITY_EDITOR || UNITY_STANDALONE
                if (Input.GetKeyDown(KeyCode.X)) swapCase.Swap(me);
#endif
            }
        }

        void Tints()
        {
            if (me == null) return;
            var cam = Camera.main;
            Color c = new Color(0, 0, 0, 0);
            if (cam != null && cam.transform.position.y < match.WaterY) c = new Color(0.05f, 0.25f, 0.25f, 0.55f);
            else if (Time.time < me.inGasUntil) c = new Color(0.35f, 0.55f, 0.1f, 0.35f);
            else if (me.Limping) c = new Color(0.5f, 0f, 0f, 0.12f + 0.1f * Mathf.Sin(Time.time * 5.5f));
            tint.color = c;
            if (breath != null) breath.volume = Mathf.MoveTowards(breath.volume, me.Limping ? 0.55f : 0f, Time.deltaTime);
        }

        // ------------------------------------------------------------------ UI bits

        Image Img(Transform parent, Color c)
        {
            var go = new GameObject("Image", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.sprite = square;
            img.color = c;
            return img;
        }

        static void Fill(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        Text Label(Transform parent, string text, int size, Vector2 pos, Color color, TextAnchor anchor)
        {
            var go = new GameObject("Text", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = new Vector2(1400, size * 1.4f);
            var t = go.AddComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.alignment = anchor;
            t.color = color;
            t.text = text;
            t.supportRichText = true;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            var sh = go.AddComponent<Shadow>();
            sh.effectColor = new Color(0, 0, 0, 0.8f);
            sh.effectDistance = new Vector2(2, -2);
            return t;
        }

        Button Btn(Transform parent, string text, Vector2 pos, Color color, UnityEngine.Events.UnityAction onClick)
        {
            var img = Img(parent, color);
            var rt = img.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = new Vector2(400, 110);
            var b = img.gameObject.AddComponent<Button>();
            b.targetGraphic = img;
            b.onClick.AddListener(onClick);
            var t = Label(rt, text, 44, Vector2.zero, Color.white, TextAnchor.MiddleCenter);
            t.rectTransform.sizeDelta = new Vector2(400, 110);
            return b;
        }
    }
}
