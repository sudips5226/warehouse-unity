using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// The start screen: pick the practice ground or a match (easy or normal bots).
public class Menu : MonoBehaviour
{
    Font font;
    Sprite square;

    public static Menu Create()
    {
        var go = new GameObject("Start screen");
        var m = go.AddComponent<Menu>();
        m.Build();
        return m;
    }

    void Build()
    {
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        square = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
        if (FindAnyObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
            es.AddComponent<StandaloneInputModule>();
        }

        var canvasGo = new GameObject("Canvas");
        canvasGo.transform.SetParent(transform);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 10;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 1f;
        canvasGo.AddComponent<GraphicRaycaster>();
        var root = (RectTransform)canvasGo.transform;

        var shade = Box(root, new Color(0, 0, 0, 0.45f));
        shade.anchorMin = Vector2.zero;
        shade.anchorMax = Vector2.one;
        shade.offsetMin = shade.offsetMax = Vector2.zero;

        if (Game.I.bunker != null)
        {
            // the bunker battle royale
            Label(root, "BUNKER", 120, new Vector2(0, 340), new Color(1f, 0.85f, 0.55f));
            Label(root, "4 squads of 3. One key. One blast door. The water rises at minute 4.", 34, new Vector2(0, 250), new Color(1, 1, 1, 0.8f));
            MenuButton(root, "PLAY", "You and 2 bot teammates against 3 bot squads. A new maze every match.", new Vector2(0, 90),
                new Color(0.6f, 0.3f, 0.2f, 0.9f), () => Go(Game.Mode.Bunker, false));
            MenuButton(root, "PLAY: EASY BOTS", "Same match, clumsier bots.", new Vector2(0, -80),
                new Color(0.22f, 0.4f, 0.65f, 0.9f), () => Go(Game.Mode.Bunker, true));
            MenuButton(root, "WAREHOUSE TRIAL", "The practice ground and the 4 vs 4 warehouse.", new Vector2(0, -250),
                new Color(0.25f, 0.27f, 0.3f, 0.9f), () => Game.LoadWarehouse());
            return;
        }
        Label(root, "WAREHOUSE", 110, new Vector2(0, 330), new Color(1f, 0.85f, 0.55f));
        Label(root, "Unity trial", 40, new Vector2(0, 240), new Color(1, 1, 1, 0.75f));

        MenuButton(root, "PRACTICE GROUND", "No enemies. Try every move and action at your own pace.", new Vector2(0, 90),
            new Color(0.2f, 0.55f, 0.3f, 0.9f), () => Go(Game.Mode.Practice, true));
        MenuButton(root, "MATCH: EASY BOTS", "4 vs 4. You get 10 seconds to get ready before it starts.", new Vector2(0, -80),
            new Color(0.22f, 0.4f, 0.65f, 0.9f), () => Go(Game.Mode.Match, true));
        MenuButton(root, "MATCH: NORMAL BOTS", "Same match, sharper bots.", new Vector2(0, -250),
            new Color(0.6f, 0.3f, 0.2f, 0.9f), () => Go(Game.Mode.Match, false));
        MenuButton(root, "BUNKER", "Back to the bunker battle royale.", new Vector2(0, -420),
            new Color(0.25f, 0.27f, 0.3f, 0.9f), () => Game.LoadBunker(false));
    }

    void Go(Game.Mode mode, bool easy)
    {
        Game.easyBots = easy;
        Destroy(gameObject);
        Game.I.Begin(mode);
    }

    RectTransform Box(Transform parent, Color c)
    {
        var go = new GameObject("Box", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.sprite = square;
        img.color = c;
        return (RectTransform)go.transform;
    }

    Text Label(Transform parent, string text, int size, Vector2 pos, Color color)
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
        t.alignment = TextAnchor.MiddleCenter;
        t.color = color;
        t.text = text;
        t.raycastTarget = false;
        var sh = go.AddComponent<Shadow>();
        sh.effectColor = new Color(0, 0, 0, 0.7f);
        sh.effectDistance = new Vector2(2, -2);
        return t;
    }

    void MenuButton(Transform parent, string title, string hint, Vector2 pos, Color color, UnityEngine.Events.UnityAction onClick)
    {
        var rt = Box(parent, color);
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = new Vector2(820, 140);
        var b = rt.gameObject.AddComponent<Button>();
        b.targetGraphic = rt.GetComponent<Image>();
        b.onClick.AddListener(onClick);
        var t = Label(rt, title, 50, new Vector2(0, 22), Color.white);
        t.rectTransform.sizeDelta = new Vector2(800, 70);
        var h = Label(rt, hint, 26, new Vector2(0, -38), new Color(1, 1, 1, 0.85f));
        h.rectTransform.sizeDelta = new Vector2(800, 40);
    }
}
