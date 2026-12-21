using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

/// The touch controls and on-screen info, built from code: a floating move stick on the left, look by
/// dragging on the right, and PUBG-style buttons (fire on both sides, aim, jump, crouch, prone, reload,
/// grenade). Top left shows the frame rate and a button that switches graphics quality, for comparing.
public class Hud : MonoBehaviour
{
    Soldier me;
    Font font;
    Sprite circle, ring, square;
    RectTransform root;

    // move stick
    RectTransform stickBase, stickKnob;
    int stickPointer = -99;
    Vector2 stickOrigin, stickVec;
    bool sprintLock;
    const float StickRadius = 110f;

    Vector2 lookDelta;
    HoldButton fireR, fireL, aim, jump, crouch, prone, reload, grenade, quality, peekL, peekR, exit, slow, view, torchBtn, brainsBtn, walkBtn;
    bool brains, walkToggle;
    Text reportText, slowLabel, viewLabel;
    int slowLevel, viewLevel;
    float shownAt;
    int peek;                      // -1 peeking left, 1 right, 0 standing straight
    Text ammoText, scoreText, feedText, fpsText, qualityText, healthText, centerText;
    Image healthFill, hitFlash, crossTop, crossBottom, crossLeft, crossRight, dot;
    bool aimToggle;
    float fpsSmoothed = 60f, worst, worstShown, fpsTimer;
    int qualityLevel = 1;

    public Vector2 Stick => stickVec;
    public bool Sprinting => sprintLock;
    public bool Firing => fireR.Held || fireL.Held;
    public bool Aiming => aimToggle;
    public int Peek => peek;
    /// Practice ground camera: 0 behind you, 1 from your right side, 2 from the front.
    public int View => viewLevel;
    /// Bunker: show what the bots near you are thinking.
    public bool Brains => brains;
    /// Bunker: WALK is on (walk however far the stick is pushed).
    public bool Walking => walkToggle;

    public static Hud Create(Soldier me)
    {
        var go = new GameObject("HUD");
        var hud = go.AddComponent<Hud>();
        hud.me = me;
        hud.Build();
        return hud;
    }

    public Vector2 TakeLook()
    {
        var d = lookDelta;
        lookDelta = Vector2.zero;
        return d;
    }

    public bool TakeJump() => jump.TakePress();
    public bool TakeCrouch() => crouch.TakePress();
    public bool TakeProne() => prone.TakePress();
    public bool TakeReload() => reload.TakePress();
    public bool TakeGrenade() => grenade.TakePress();

    // ------------------------------------------------------------------ building

    void Build()
    {
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        circle = MakeCircle(128, false);
        ring = MakeCircle(128, true);
        square = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));

        if (FindAnyObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
            es.AddComponent<StandaloneInputModule>();
        }
        Input.multiTouchEnabled = true;

        var canvasGo = new GameObject("Canvas");
        canvasGo.transform.SetParent(transform);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 1f;
        canvasGo.AddComponent<GraphicRaycaster>();
        root = (RectTransform)canvasGo.transform;

        // the safe area keeps buttons away from the notch and the home bar
        var safe = NewRect("Safe", root);
        var sa = Screen.safeArea;
        safe.anchorMin = new Vector2(sa.xMin / Screen.width, sa.yMin / Screen.height);
        safe.anchorMax = new Vector2(sa.xMax / Screen.width, sa.yMax / Screen.height);
        safe.offsetMin = safe.offsetMax = Vector2.zero;

        // look area: the right 60% of the screen, under the buttons
        var lookArea = NewImage("Look", safe, square, new Color(0, 0, 0, 0));
        Stretch(lookArea.rectTransform, new Vector2(0.4f, 0), new Vector2(1, 1));
        var la = lookArea.gameObject.AddComponent<DragArea>();
        la.onDrag = d => lookDelta += d * (1080f / Screen.height);

        // move area: the left 40%
        var moveArea = NewImage("Move", safe, square, new Color(0, 0, 0, 0));
        Stretch(moveArea.rectTransform, new Vector2(0, 0), new Vector2(0.4f, 0.75f));
        var ma = moveArea.gameObject.AddComponent<DragArea>();
        ma.onDown = StickDown;
        ma.onMove = StickMove;
        ma.onUp = StickUp;
        stickBase = NewImage("StickBase", safe, ring, new Color(1, 1, 1, 0.35f)).rectTransform;
        stickBase.sizeDelta = Vector2.one * StickRadius * 2.2f;
        stickKnob = NewImage("StickKnob", stickBase, circle, new Color(1, 1, 1, 0.55f)).rectTransform;
        stickKnob.sizeDelta = Vector2.one * 90f;
        stickBase.GetComponent<Image>().raycastTarget = false;
        stickKnob.GetComponent<Image>().raycastTarget = false;
        PlaceStickHome();

        // buttons (positions in reference pixels from the bottom-right / bottom-left corners)
        fireR = Button(safe, "FIRE", new Vector2(1, 0), new Vector2(-230, 250), 190, new Color(0.9f, 0.25f, 0.2f, 0.55f));
        fireR.onDrag = d => lookDelta += d * (1080f / Screen.height);
        fireL = Button(safe, "FIRE", new Vector2(0, 0), new Vector2(150, 560), 120, new Color(0.9f, 0.25f, 0.2f, 0.45f));
        aim = Button(safe, "AIM", new Vector2(1, 0), new Vector2(-420, 420), 120, new Color(1, 1, 1, 0.3f));
        jump = Button(safe, "JUMP", new Vector2(1, 0), new Vector2(-100, 470), 110, new Color(1, 1, 1, 0.3f));
        crouch = Button(safe, "CROUCH", new Vector2(1, 0), new Vector2(-440, 110), 110, new Color(1, 1, 1, 0.3f));
        prone = Button(safe, "PRONE", new Vector2(1, 0), new Vector2(-300, 70), 100, new Color(1, 1, 1, 0.3f));
        reload = Button(safe, "RELOAD", new Vector2(1, 0), new Vector2(-560, 250), 100, new Color(1, 1, 1, 0.3f));
        grenade = Button(safe, "NADE", new Vector2(1, 0), new Vector2(-100, 650), 100, new Color(1, 1, 1, 0.3f));
        peekL = Button(safe, "PEEK L", new Vector2(1, 0), new Vector2(-640, 430), 90, new Color(1, 1, 1, 0.3f));
        peekR = Button(safe, "PEEK R", new Vector2(1, 0), new Vector2(-520, 560), 90, new Color(1, 1, 1, 0.3f));
        exit = Button(safe, "MENU", new Vector2(0, 1), new Vector2(190, -175), 90, new Color(1, 1, 1, 0.25f));
        if (Game.I.IsPractice)
        {
            slow = Button(safe, "SPEED", new Vector2(0, 1), new Vector2(300, -175), 90, new Color(1, 1, 1, 0.25f));
            view = Button(safe, "VIEW", new Vector2(0, 1), new Vector2(410, -175), 90, new Color(1, 1, 1, 0.25f));
            slowLabel = slow.GetComponentInChildren<Text>();
            viewLabel = view.GetComponentInChildren<Text>();
        }
        quality = Button(safe, "GFX", new Vector2(0, 1), new Vector2(70, -150), 90, new Color(1, 1, 1, 0.25f));
        if (Bunker.BunkerMatch.I != null)
        {
            torchBtn = Button(safe, "TORCH", new Vector2(1, 0), new Vector2(-640, 110), 95, new Color(1f, 0.9f, 0.5f, 0.35f));
            brainsBtn = Button(safe, "BRAINS", new Vector2(0, 1), new Vector2(300, -175), 90, new Color(0.6f, 0.9f, 1f, 0.25f));
            // walking: tap WALK (or push the stick only part way); pulling the stick up into a sprint turns it off
            walkBtn = Button(safe, "WALK", new Vector2(0, 0), new Vector2(150, 740), 100, new Color(1, 1, 1, 0.3f));
            qualityLevel = Application.isMobilePlatform ? 0 : 1;      // phones start on LOW in the bunker (lots of lights)
        }

        ammoText = NewText("Ammo", safe, 44, TextAnchor.MiddleCenter, new Vector2(1, 0), new Vector2(-230, 400));
        healthText = NewText("HealthText", safe, 26, TextAnchor.MiddleCenter, new Vector2(0.5f, 0), new Vector2(0, 80));
        var hb = NewImage("HealthBack", safe, square, new Color(0, 0, 0, 0.45f)).rectTransform;
        hb.anchorMin = hb.anchorMax = new Vector2(0.5f, 0);
        hb.anchoredPosition = new Vector2(0, 45);
        hb.sizeDelta = new Vector2(520, 16);
        healthFill = NewImage("Health", hb, square, new Color(0.92f, 0.92f, 0.9f, 0.9f));
        Stretch(healthFill.rectTransform, Vector2.zero, Vector2.one);
        healthFill.type = Image.Type.Filled;
        healthFill.fillMethod = Image.FillMethod.Horizontal;

        scoreText = NewText("Score", safe, 38, TextAnchor.MiddleCenter, new Vector2(0.5f, 1), new Vector2(0, -45));
        feedText = NewText("Feed", safe, 26, TextAnchor.UpperRight, new Vector2(1, 1), new Vector2(Bunker.BunkerMatch.I != null ? -560 : -230, -90));   // bunker: left of the map
        feedText.rectTransform.sizeDelta = new Vector2(400, 200);
        fpsText = NewText("Fps", safe, 26, TextAnchor.UpperLeft, new Vector2(0, 1), new Vector2(170, -50));
        fpsText.rectTransform.sizeDelta = new Vector2(300, 60);
        qualityText = NewText("Quality", safe, 22, TextAnchor.UpperLeft, new Vector2(0, 1), new Vector2(170, -100));
        qualityText.rectTransform.sizeDelta = new Vector2(400, 60);
        reportText = NewText("Report", safe, 30, TextAnchor.MiddleCenter, new Vector2(0.5f, 1), new Vector2(0, -105));
        reportText.rectTransform.sizeDelta = new Vector2(1400, 50);
        shownAt = Time.time;
        centerText = NewText("Center", safe, 54, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0, 160));
        centerText.rectTransform.sizeDelta = new Vector2(900, 100);

        // crosshair: four short lines that spread with movement
        var cross = NewRect("Cross", root);
        cross.anchorMin = cross.anchorMax = new Vector2(0.5f, 0.5f);
        crossTop = Line(cross, new Vector2(3, 16));
        crossBottom = Line(cross, new Vector2(3, 16));
        crossLeft = Line(cross, new Vector2(16, 3));
        crossRight = Line(cross, new Vector2(16, 3));
        dot = Line(cross, new Vector2(4, 4));

        hitFlash = NewImage("Hurt", root, square, new Color(0.6f, 0, 0, 0));
        Stretch(hitFlash.rectTransform, Vector2.zero, Vector2.one);
        hitFlash.raycastTarget = false;

        ApplyQuality();
    }

    HoldButton Button(RectTransform parent, string label, Vector2 corner, Vector2 pos, float size, Color color)
    {
        var img = NewImage(label, parent, circle, color);
        var rt = img.rectTransform;
        rt.anchorMin = rt.anchorMax = corner;
        rt.anchoredPosition = pos;
        rt.sizeDelta = Vector2.one * size;
        var t = NewText("Label", rt, Mathf.RoundToInt(size * 0.2f), TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), Vector2.zero);
        t.text = label;
        t.raycastTarget = false;
        var b = img.gameObject.AddComponent<HoldButton>();
        b.image = img;
        b.baseColor = color;
        return b;
    }

    Image Line(RectTransform parent, Vector2 size)
    {
        var i = NewImage("Line", parent, square, new Color(1, 1, 1, 0.85f));
        i.rectTransform.sizeDelta = size;
        i.raycastTarget = false;
        var sh = i.gameObject.AddComponent<Shadow>();
        sh.effectColor = new Color(0, 0, 0, 0.6f);
        return i;
    }

    static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    static Image NewImage(string name, Transform parent, Sprite sprite, Color color)
    {
        var rt = NewRect(name, parent);
        var img = rt.gameObject.AddComponent<Image>();
        img.sprite = sprite;
        img.color = color;
        return img;
    }

    Text NewText(string name, Transform parent, int size, TextAnchor align, Vector2 anchor, Vector2 pos)
    {
        var rt = NewRect(name, parent);
        rt.anchorMin = rt.anchorMax = anchor;
        rt.anchoredPosition = pos;
        rt.sizeDelta = new Vector2(300, 80);
        var t = rt.gameObject.AddComponent<Text>();
        t.font = font;
        t.fontSize = size;
        t.alignment = align;
        t.color = Color.white;
        t.raycastTarget = false;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        var sh = rt.gameObject.AddComponent<Shadow>();
        sh.effectColor = new Color(0, 0, 0, 0.7f);
        sh.effectDistance = new Vector2(2, -2);
        return t;
    }

    static void Stretch(RectTransform rt, Vector2 min, Vector2 max)
    {
        rt.anchorMin = min;
        rt.anchorMax = max;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
    }

    static Sprite MakeCircle(int size, bool hollow)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        float r = size / 2f - 1f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(size / 2f, size / 2f));
                float a = Mathf.Clamp01(r - d);
                if (hollow) a *= Mathf.Clamp01(d - (r - 5f));
                else a *= 0.35f + 0.65f * Mathf.Clamp01((r - d) / 6f);
                tex.SetPixel(x, y, new Color(1, 1, 1, a));
            }
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
    }

    // ------------------------------------------------------------------ stick

    void PlaceStickHome()
    {
        stickBase.anchorMin = stickBase.anchorMax = Vector2.zero;
        stickBase.anchoredPosition = new Vector2(330, 260);
        stickKnob.anchoredPosition = Vector2.zero;
    }

    Vector2 ToCanvas(Vector2 screen)
    {
        RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)stickBase.parent, screen, null, out var local);
        var prt = (RectTransform)stickBase.parent;
        return local + prt.rect.size * prt.pivot;    // from the parent's bottom-left corner
    }

    void StickDown(PointerEventData e)
    {
        stickPointer = e.pointerId;
        stickOrigin = ToCanvas(e.position);
        stickBase.anchoredPosition = stickOrigin;
        StickMove(e);
    }

    void StickMove(PointerEventData e)
    {
        if (e.pointerId != stickPointer) return;
        Vector2 off = ToCanvas(e.position) - stickOrigin;
        // pull the stick well past the top of the ring to lock sprinting on
        if (off.y > StickRadius * 1.7f && Mathf.Abs(off.x) < StickRadius) sprintLock = true;
        else if (off.y < StickRadius * 0.3f) sprintLock = false;
        Vector2 v = Vector2.ClampMagnitude(off, StickRadius);
        stickKnob.anchoredPosition = v;
        stickVec = v / StickRadius;
    }

    void StickUp(PointerEventData e)
    {
        if (e.pointerId != stickPointer) return;
        stickPointer = -99;
        stickVec = Vector2.zero;
        if (!sprintLock) PlaceStickHome();
        else stickKnob.anchoredPosition = new Vector2(0, StickRadius);
    }

    // ------------------------------------------------------------------ every frame

    void Update()
    {
        if (sprintLock && stickPointer == -99)
        {
            stickVec = new Vector2(0, 1);           // keeps sprinting until you touch the stick again
            if (me.InCombat || me.Crouched || me.Prone) { sprintLock = false; PlaceStickHome(); stickVec = Vector2.zero; }
        }
        if (aim.TakePress()) aimToggle = !aimToggle;
        if (me.Dead) aimToggle = false;
        // peek: tap to lean out around cover, tap again (or the other side) to change
        if (peekL.TakePress()) peek = peek == -1 ? 0 : -1;
        if (peekR.TakePress()) peek = peek == 1 ? 0 : 1;
        if (me.Dead || me.Prone) peek = 0;
        peekL.image.color = peek == -1 ? new Color(1f, 0.85f, 0.3f, 0.6f) : peekL.baseColor;
        peekR.image.color = peek == 1 ? new Color(1f, 0.85f, 0.3f, 0.6f) : peekR.baseColor;
        if (quality.TakePress()) { qualityLevel = (qualityLevel + 1) % 3; ApplyQuality(); }
        if (exit.TakePress()) { Game.BackToMenu(); return; }
        if (torchBtn != null)
        {
            if (torchBtn.TakePress()) me.torchOn = !me.torchOn;
            torchBtn.image.color = me.torchOn ? new Color(1f, 0.9f, 0.5f, 0.6f) : torchBtn.baseColor;
            if (brainsBtn.TakePress()) brains = !brains;
            if (walkBtn.TakePress()) walkToggle = !walkToggle;
            if (sprintLock || me.Dead) walkToggle = false;
            walkBtn.image.color = walkToggle ? new Color(0.6f, 1f, 0.6f, 0.6f) : walkBtn.baseColor;
            brainsBtn.image.color = brains ? new Color(0.6f, 0.9f, 1f, 0.6f) : brainsBtn.baseColor;
        }
        if (slow != null)
        {
            if (slow.TakePress()) { slowLevel = (slowLevel + 1) % 3; Time.timeScale = slowLevel == 0 ? 1f : slowLevel == 1 ? 0.5f : 0.25f; }
            slowLabel.text = slowLevel == 0 ? "SPEED\n1x" : slowLevel == 1 ? "SPEED\n1/2" : "SPEED\n1/4";
            if (view.TakePress()) viewLevel = (viewLevel + 1) % 3;
            viewLabel.text = viewLevel == 0 ? "VIEW\nBACK" : viewLevel == 1 ? "VIEW\nSIDE" : "VIEW\nFRONT";
        }

        ammoText.text = (me.Reloading ? "RELOAD" : $"{me.ammo} / {me.Mag}") + (Bunker.BunkerMatch.I != null ? $"  <size=26>{me.G.name}</size>" : "") + (me.grenades >= 0 ? $"\n<size=28>GRENADES {me.grenades}</size>" : "");
        ammoText.supportRichText = true;
        healthFill.fillAmount = me.health / 100f;
        healthFill.color = me.health > 30 ? new Color(0.92f, 0.92f, 0.9f, 0.9f) : new Color(0.95f, 0.3f, 0.25f, 0.95f);
        healthText.text = me.Dead ? "" : Mathf.CeilToInt(me.health).ToString();
        var g = Game.I;
        scoreText.supportRichText = true;
        feedText.text = string.Join("\n", g.feed);
        if (Bunker.BunkerMatch.I != null)
        {
            var b = Bunker.BunkerMatch.I;
            scoreText.text = b.ScoreLine();
            reportText.text = "";
            centerText.supportRichText = true;
            centerText.fontSize = 46;
            centerText.text = b.CenterLine(me);
        }
        else if (g.IsPractice)
        {
            scoreText.text = "PRACTICE GROUND";
            reportText.text = me.MoveReport();
            centerText.fontSize = 34;
            centerText.text = Time.time - shownAt < 7f ? "No enemies here. The three targets at the far end never shoot back.\nSPEED slows the game down, VIEW moves the camera round your soldier." : "";
        }
        else
        {
            scoreText.text = $"<color=#7fb2ff>{g.score[0]}</color>   {g.killsToWin}   <color=#ffb070>{g.score[1]}</color>";
            reportText.text = "";
            centerText.fontSize = 54;
            if (g.Waiting) centerText.text = $"GET READY\nMatch starts in {Mathf.CeilToInt(g.SecondsToStart)}";
            else if (g.SecondsToStart <= 0f && Time.time - shownAt < Game.GetReadySeconds + 1.5f) centerText.text = "GO!";
            else centerText.text = me.Dead ? "YOU WERE KILLED" : "";
        }
        float hurt = Mathf.Clamp01(1f - (Time.time - me.lastHitTime) / 0.6f) * 0.35f;
        hitFlash.color = new Color(0.6f, 0f, 0f, hurt);

        // crosshair gap grows when moving or firing from the hip
        float gap = me.wantAim ? 6f : 14f + me.Velocity.magnitude * 5f + (me.wantFire ? 10f : 0f);
        crossTop.rectTransform.anchoredPosition = new Vector2(0, gap + 8);
        crossBottom.rectTransform.anchoredPosition = new Vector2(0, -gap - 8);
        crossLeft.rectTransform.anchoredPosition = new Vector2(-gap - 8, 0);
        crossRight.rectTransform.anchoredPosition = new Vector2(gap + 8, 0);

        // frame rate: smoothed, plus the slowest frame in the last second
        float dt = Time.unscaledDeltaTime;
        fpsSmoothed = Mathf.Lerp(fpsSmoothed, 1f / Mathf.Max(dt, 1e-4f), 0.05f);
        worst = Mathf.Max(worst, dt);
        fpsTimer += dt;
        if (fpsTimer > 1f) { worstShown = worst; worst = 0f; fpsTimer = 0f; }
        fpsText.text = $"{fpsSmoothed:0} FPS   slowest {worstShown * 1000f:0} ms";
    }

    void ApplyQuality()
    {
        var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        string[] names = { "LOW", "HIGH", "ULTRA" };
        if (urp != null)
        {
            urp.renderScale = qualityLevel == 0 ? 0.7f : qualityLevel == 1 ? 0.85f : 1f;
            urp.shadowDistance = qualityLevel == 0 ? 0f : qualityLevel == 1 ? 30f : 45f;
            urp.msaaSampleCount = qualityLevel == 2 ? 4 : qualityLevel == 1 ? 2 : 1;
        }
        if (Game.I != null && Game.I.ssao != null) Game.I.ssao.SetActive(qualityLevel >= 1);
        if (Game.I != null && Game.I.sun != null) Game.I.sun.shadows = qualityLevel == 0 ? LightShadows.None : LightShadows.Soft;
        qualityText.text = $"GRAPHICS: {names[qualityLevel]}" + (urp != null ? $"  ({Screen.width * urp.renderScale:0}x{Screen.height * urp.renderScale:0})" : "");
    }
}

/// A round button you hold (fire, aim) or tap (jump, crouch...). Fire also lets you drag to look.
public class HoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IDragHandler
{
    public Image image;
    public Color baseColor;
    public System.Action<Vector2> onDrag;
    int pointer = -99;
    bool pressed;

    public bool Held => pointer != -99;

    public bool TakePress()
    {
        bool p = pressed;
        pressed = false;
        return p;
    }

    public void OnPointerDown(PointerEventData e)
    {
        pointer = e.pointerId;
        pressed = true;
        image.color = new Color(baseColor.r, baseColor.g, baseColor.b, Mathf.Min(1f, baseColor.a + 0.3f));
    }

    public void OnPointerUp(PointerEventData e)
    {
        if (e.pointerId != pointer) return;
        pointer = -99;
        image.color = baseColor;
    }

    public void OnDrag(PointerEventData e)
    {
        if (e.pointerId == pointer) onDrag?.Invoke(e.delta);
    }
}

/// A see-through area that reports touches and drags (the look area and the move area).
public class DragArea : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IDragHandler
{
    public System.Action<Vector2> onDrag;
    public System.Action<PointerEventData> onDown, onMove, onUp;

    public void OnPointerDown(PointerEventData e) => onDown?.Invoke(e);
    public void OnPointerUp(PointerEventData e) => onUp?.Invoke(e);

    public void OnDrag(PointerEventData e)
    {
        onDrag?.Invoke(e.delta);
        onMove?.Invoke(e);
    }
}
