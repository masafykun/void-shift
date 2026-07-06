using System.Collections.Generic;
using UnityEngine;

// VOID SHIFT — a gravity-inversion runner where THE GROUND ITSELF DISAPPEARS.
// You auto-run down a neon corridor pinned to the FLOOR or the CEILING. One input = FLIP GRAVITY:
// the runner arcs to the other surface. But unlike the studio's earlier flip-runners, there are no
// bars to dodge (gravity-dash), no cells to greed (polar-rush), no blades to graze (razor-flip),
// no twin to mirror (twin-flip), no walls to smash (flip-smash). Here BOTH ribbons are broken by
// GAPS torn open into the VOID. Where the floor drops away, the ceiling is solid — and vice versa.
// Stand on a surface as its gap reaches you and you PLUNGE into the abyss = GAME OVER. The whole game
// is reading which ribbon is about to vanish and flipping to the one that still holds you.
//
// Studio identity (built fresh, not a clone):
//   * VOID GAPS: complementary holes in floor & ceiling. At least one surface is always solid, so a
//     flip in time is ALWAYS a way out. Falling in is a real plunge: the runner drops through the hole
//     into darkness, the camera lurches, then GAME OVER.
//   * SHARDS: glowing shards ride the SAFE surface across each gap — commit to the correct flip and
//     you sweep them up, chaining a COMBO and a rising pentatonic. The chain fills BOOST -> OVERDRIVE
//     (score x2 + speed surge + widened FOV + a warm bloom + after-image trail).
//   * CLUTCH: flip LATE — leave a vanishing surface with the void's edge nearly under your feet — and
//     it counts as a CLUTCH escape for bonus + boost. Cautious early flips keep you alive but scoreless.
//   * ESCALATION: forward speed, gap width and gap frequency all ramp, and after the warm-up the gaps
//     stop strictly alternating (double-gaps on one surface) so the flip rhythm has to be READ, not
//     metronomed.
//
// Accessibility: the opening gap is on the CEILING (opposite the floor start) = a free intro that
// teaches "flip when your ground vanishes." Gap spacing is derived from real speed so a flip is ALWAYS
// possible in time; lethal only when the runner is actually standing over a hole (the very lip is
// survivable); the first manual tap starts a fresh gentle run.
//
// 100% code-generated for reliable WebGL with engine-code stripping disabled: NO Rigidbody / NO
// colliders. The runner is a pure-Transform gravity integrator; every hit test is arithmetic. Juice
// supplies strip-safe FX/BGM. The default scene camera/light are stripped and rebuilt so we never
// double-light, and any leftover primitive from the built scene is removed on boot.
public class VoidShift : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        Application.runInBackground = true;
        var go = new GameObject("__VoidShift");
        go.AddComponent<VoidShift>();
        DontDestroyOnLoad(go);
    }

    // ---- corridor geometry ----
    const float CH     = 3.0f;    // corridor half-height: floor y=-CH, ceiling y=+CH
    const float HALFX  = 3.0f;    // corridor half-width (visual)
    const float RR     = 0.4f;    // runner radius (visual / grab)
    const float FLOORY = -CH, CEILY = CH;

    // ---- motion / difficulty ----
    const float SPD_BASE = 14f;
    const float SPD_MAX  = 27f;
    const float SPD_RAMP = 0.40f;    // +units/s of forward speed per second survived
    const float GACC     = 60f;      // gravity accel of the flip arc
    const float MAX_DT   = 0.05f;

    static readonly float TARC = Mathf.Sqrt(2f * (2f * CH) / GACC); // from-rest floor<->ceiling arc time

    const float GAP_BASE   = 6.0f;   // z-length of a void gap (grows with time)
    const float GAP_MAX    = 8.6f;
    const float CLUTCH_WIN  = 3.2f;  // leaving a surface with the gap lip this close (z) = CLUTCH
    const float LETHAL_PAD  = 0.12f; // shrink the lethal span so standing right on the lip survives

    enum State { Run, Over }
    State state = State.Run;

    // ---------------------------------------------------------------- entities
    class Gap
    {
        public Transform tr; public Material lipMat;
        public float z, halfLen; public bool floor;
        public bool leftMark;   // player has already flipped off this surface for this gap (clutch scored)
    }
    class Shard { public Transform tr; public Material mat; public float z, y; public bool floor; public bool taken; }
    class Rung  { public Transform tr; public bool floor; }
    class Ghost { public Transform tr; public Material mat; public float life; }

    readonly List<Gap>   gaps   = new List<Gap>();
    readonly List<Shard> shards = new List<Shard>();
    readonly List<Rung>  rungs  = new List<Rung>();
    readonly List<Ghost> ghosts = new List<Ghost>();

    // ---------------------------------------------------------------- scene refs
    Transform cam; Camera camComp;
    Transform runner, dart; Material dartCore, dartBody;
    Material floorRailMat, ceilRailMat;
    Light sun;
    TextMesh hudScore, hudBest, comboText, banner, dbg, hint;
    Transform boostFill, boostBack, odTint;
    Material boostMat;

    // ---------------------------------------------------------------- run state
    float playerY, vy; int gravSign = 1;   // +1 = gravity pulls to floor (rest on floor)
    bool  falling;                         // plunging into the void (death anim)
    float fwdSpeed, surge, runTime, distScore;
    int   score, best, comboC, shardCount, extraScore;
    float boost;                           // 0..1 boost meter
    bool  overdrive; float odTimer, odFlash;
    int   gapParity;                       // spawn alternation seed
    float spawnZ;

    // input
    bool ptrDown, ptrWasDown, flipQueued;
    bool attract = true; float attractCd;

    // camera / hud
    float camY; Vector3 camVel; float shakeT;
    float halfH = 5f, halfW = 8f, hudScale = 1f;
    const float HUD_Z = 7f, FOV = 58f;
    bool showDbg; float fps, bannerTimer, overTimer;

    const float OD_DURATION = 6.5f;

    // ===================================================================== boot
    void Start()
    {
        foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(c.gameObject);
        foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) Destroy(l.gameObject);
        foreach (var mr in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            if (mr.gameObject.name == "Cube" || mr.gameObject.name == "Sphere") Destroy(mr.gameObject);

        best = PlayerPrefs.GetInt("voidshift_best", 0);

        BuildEnvironment();
        BuildCamera();
        BuildCorridor();
        BuildRunner();
        BuildHud();
        ResetRun(true);
    }

    // ===================================================================== materials
    static Material Mat(Color c, float metallic, float smooth, float emi)
    {
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
        if (emi > 0f && m.HasProperty("_EmissionColor"))
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", c * emi);
        }
        return m;
    }

    // Full-bright unlit (Sprites/Default is always present in the WebGL build; URP/Unlit is stripped).
    static Material MatUnlit(Color c)
    {
        var sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
        var m = new Material(sh) { color = c };
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        return m;
    }

    static void NoCollide(GameObject g) { var c = g.GetComponent<Collider>(); if (c) Destroy(c); }

    static readonly Color VOIDCOL = new Color(0.03f, 0.03f, 0.07f);

    // ===================================================================== environment
    void BuildEnvironment()
    {
        sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(0.9f, 0.93f, 1f);
        sun.intensity = 1.05f;
        sun.transform.rotation = Quaternion.Euler(42f, -20f, 0f);
        sun.shadows = LightShadows.None;

        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor     = new Color(0.28f, 0.33f, 0.55f);
        RenderSettings.ambientEquatorColor = new Color(0.14f, 0.15f, 0.32f);
        RenderSettings.ambientGroundColor  = new Color(0.04f, 0.04f, 0.12f);

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = VOIDCOL;
        RenderSettings.fogStartDistance = 26f;
        RenderSettings.fogEndDistance = 104f;
    }

    void BuildCamera()
    {
        var cgo = new GameObject("MainCamera");
        cgo.tag = "MainCamera";
        camComp = cgo.AddComponent<Camera>();
        camComp.clearFlags = CameraClearFlags.SolidColor;
        camComp.backgroundColor = VOIDCOL;
        camComp.fieldOfView = FOV;
        camComp.farClipPlane = 260f;
        cgo.AddComponent<AudioListener>();
        cam = cgo.transform;
        cam.position = new Vector3(0f, 0f, -9f);
        cam.LookAt(new Vector3(0f, 0f, 12f));
    }

    // ===================================================================== corridor
    void BuildCorridor()
    {
        // floor & ceiling: a DIM base slab with a bright inner rim (the rim reads as the surface line;
        // a gap will overlay a void-dark slab that BREAKS the rim = a hole punched in the ribbon).
        floorRailMat = BuildRail(FLOORY, new Color(0.10f, 0.72f, 0.95f));
        ceilRailMat  = BuildRail(CEILY,  new Color(0.95f, 0.28f, 0.72f));

        // scrolling speed rungs on both surfaces
        for (int i = 0; i < 26; i++)
        {
            bool fl = (i % 2 == 0);
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(g); g.name = "Rung";
            g.transform.localScale = new Vector3(HALFX * 2f - 0.4f, 0.05f, 0.16f);
            var col = fl ? new Color(0.10f, 0.65f, 0.9f) : new Color(0.9f, 0.28f, 0.68f);
            g.GetComponent<Renderer>().sharedMaterial = MatUnlit(col * 0.8f);
            rungs.Add(new Rung { tr = g.transform, floor = fl });
        }
        LayoutRungs(0f);

        BuildEdge(+HALFX);
        BuildEdge(-HALFX);
    }

    Material BuildRail(float y, Color glow)
    {
        var root = new GameObject(y < 0 ? "FloorRail" : "CeilRail").transform;
        var slab = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(slab);
        slab.transform.SetParent(root, false);
        slab.transform.localScale = new Vector3(HALFX * 2f, 0.3f, 320f);
        slab.transform.localPosition = new Vector3(0f, y < 0 ? y - 0.15f : y + 0.15f, 120f);
        slab.GetComponent<Renderer>().sharedMaterial = Mat(new Color(0.08f, 0.08f, 0.15f), 0.2f, 0.35f, 0f);

        var rim = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(rim);
        rim.transform.SetParent(root, false);
        rim.transform.localScale = new Vector3(HALFX * 2f, 0.12f, 320f);
        rim.transform.localPosition = new Vector3(0f, y < 0 ? y + 0.02f : y - 0.02f, 120f);
        var rimMat = MatUnlit(glow);
        rim.GetComponent<Renderer>().sharedMaterial = rimMat;
        return rimMat;
    }

    void BuildEdge(float x)
    {
        var e = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(e); e.name = "Edge";
        e.transform.localScale = new Vector3(0.08f, CH * 2f, 320f);
        e.transform.localPosition = new Vector3(x, 0f, 120f);
        e.GetComponent<Renderer>().sharedMaterial = Mat(new Color(0.09f, 0.11f, 0.28f), 0.2f, 0.4f, 0f);
        // thin bright glow strip along each edge for depth (not a flat wall)
        var strip = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(strip); strip.name = "EdgeGlow";
        strip.transform.localScale = new Vector3(0.05f, 0.1f, 320f);
        strip.transform.localPosition = new Vector3(x + (x > 0 ? -0.06f : 0.06f), 0f, 120f);
        strip.GetComponent<Renderer>().sharedMaterial = MatUnlit(new Color(0.35f, 0.45f, 0.85f, 1f));
    }

    void LayoutRungs(float scroll)
    {
        float span = 120f, step = span / (rungs.Count * 0.5f);
        int fi = 0, ci = 0;
        foreach (var r in rungs)
        {
            int idx = r.floor ? fi++ : ci++;
            float z = Mathf.Repeat(idx * step * 2f - scroll, span) - 4f;
            r.tr.position = new Vector3(0f, r.floor ? FLOORY + 0.12f : CEILY - 0.12f, z);
        }
    }

    // ===================================================================== runner
    void BuildRunner()
    {
        runner = new GameObject("Runner").transform;
        dart = new GameObject("Dart").transform;
        dart.SetParent(runner, false);

        dartBody = Mat(new Color(0.95f, 0.97f, 1f), 0.5f, 0.6f, 0.12f);
        var body = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(body);
        body.transform.SetParent(dart, false);
        body.transform.localScale = new Vector3(0.7f, 0.5f, 1.2f);
        body.GetComponent<Renderer>().sharedMaterial = dartBody;

        var nose = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(nose);
        nose.transform.SetParent(dart, false);
        nose.transform.localScale = new Vector3(0.5f, 0.5f, 0.5f);
        nose.transform.localPosition = new Vector3(0f, 0f, 0.75f);
        nose.transform.localRotation = Quaternion.Euler(0f, 45f, 0f);
        nose.GetComponent<Renderer>().sharedMaterial = dartBody;

        var core = GameObject.CreatePrimitive(PrimitiveType.Sphere); NoCollide(core);
        core.transform.SetParent(dart, false);
        core.transform.localScale = Vector3.one * 0.42f;
        core.transform.localPosition = new Vector3(0f, 0f, -0.1f);
        dartCore = MatUnlit(new Color(0.2f, 0.95f, 1f));
        core.GetComponent<Renderer>().sharedMaterial = dartCore;

        for (int s = -1; s <= 1; s += 2)
        {
            var fin = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(fin);
            fin.transform.SetParent(dart, false);
            fin.transform.localScale = new Vector3(0.5f, 0.1f, 0.5f);
            fin.transform.localPosition = new Vector3(0.4f * s, 0f, -0.42f);
            fin.transform.localRotation = Quaternion.Euler(0f, 0f, 22f * s);
            fin.GetComponent<Renderer>().sharedMaterial = Mat(new Color(0.5f, 0.55f, 0.7f), 0.4f, 0.5f, 0.05f);
        }
    }

    // ===================================================================== HUD
    TextMesh MakeText(float size, Color c, TextAnchor anchor, TextAlignment align)
    {
        var t = new GameObject("T").AddComponent<TextMesh>();
        t.fontSize = 96; t.characterSize = size; t.color = c; t.anchor = anchor; t.alignment = align;
        t.transform.SetParent(cam, false);
        t.transform.localRotation = Quaternion.identity;
        return t;
    }

    Transform MakeBar(Color c, out Material mat)
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(q); q.name = "Bar";
        mat = MatUnlit(c);
        q.GetComponent<Renderer>().sharedMaterial = mat;
        q.transform.SetParent(cam, false);
        q.transform.localRotation = Quaternion.identity;
        return q.transform;
    }

    void BuildHud()
    {
        Material bb;
        boostBack = MakeBar(new Color(0.13f, 0.15f, 0.27f, 0.85f), out bb);
        boostFill = MakeBar(new Color(1f, 0.8f, 0.25f, 1f), out boostMat);

        hudScore = MakeText(0.085f, Color.white, TextAnchor.UpperLeft, TextAlignment.Left);
        hudBest  = MakeText(0.060f, new Color(0.9f, 0.95f, 1f), TextAnchor.UpperRight, TextAlignment.Right);
        comboText= MakeText(0.13f, new Color(1f, 0.9f, 0.4f), TextAnchor.MiddleCenter, TextAlignment.Center);
        banner   = MakeText(0.12f, Color.white, TextAnchor.MiddleCenter, TextAlignment.Center);
        hint     = MakeText(0.055f, new Color(0.85f, 0.95f, 1f), TextAnchor.MiddleCenter, TextAlignment.Center);
        dbg      = MakeText(0.040f, new Color(0.7f, 1f, 0.75f), TextAnchor.LowerLeft, TextAlignment.Left);
        dbg.gameObject.SetActive(false);

        Material ot;
        odTint = MakeBar(new Color(1f, 0.78f, 0.2f, 0f), out ot);
        odTint.localPosition = new Vector3(0f, 0f, HUD_Z + 1.5f);
        odTint.localScale = new Vector3(90f, 60f, 1f);

        comboText.text = ""; banner.text = "";
        AdjustHud();
    }

    void AdjustHud()
    {
        if (camComp == null) return;
        float aspect = Mathf.Max(0.35f, camComp.aspect);
        halfH = HUD_Z * Mathf.Tan(camComp.fieldOfView * 0.5f * Mathf.Deg2Rad);
        halfW = halfH * aspect;
        const float REF = 7.4f;
        hudScale = Mathf.Clamp(halfW / REF, 0.42f, 1.2f);
        bool portrait = aspect < 0.95f;
        float ix = halfW * (portrait ? 0.97f : 0.93f), topY = halfH * 0.9f;

        hudScore.transform.localPosition = new Vector3(-ix, topY, HUD_Z); hudScore.characterSize = (portrait ? 0.052f : 0.082f) * hudScale;
        hudBest.transform.localPosition  = new Vector3( ix, topY, HUD_Z); hudBest.characterSize  = (portrait ? 0.044f : 0.056f) * hudScale;

        float barW = halfW * 1.72f, barH = halfH * 0.05f, barY = halfH * 0.70f;
        boostBack.localPosition = new Vector3(0f, barY, HUD_Z); boostBack.localScale = new Vector3(barW, barH, 1f);
        UpdateBoostBar(barW, barH, barY);

        dbg.transform.localPosition       = new Vector3(-ix, -halfH * 0.30f, HUD_Z); dbg.characterSize = 0.04f * hudScale;
        comboText.transform.localPosition = new Vector3(0f, -halfH * 0.42f, HUD_Z);
        float bannerY = (state == State.Over) ? halfH * 0.05f : halfH * 0.40f;
        banner.transform.localPosition    = new Vector3(0f, bannerY, HUD_Z); banner.characterSize = (portrait ? 0.09f : 0.115f) * hudScale;
        hint.transform.localPosition       = new Vector3(0f, -halfH * 0.66f, HUD_Z); hint.characterSize = (portrait ? 0.042f : 0.055f) * hudScale;
    }

    void UpdateBoostBar(float barW, float barH, float barY)
    {
        float f = Mathf.Clamp01(boost);
        boostFill.localScale = new Vector3(barW * f, barH * 0.72f, 1f);
        boostFill.localPosition = new Vector3(-barW * 0.5f + barW * f * 0.5f, barY, HUD_Z - 0.02f);
        boostMat.color = overdrive ? new Color(1f, 0.55f, 0.15f, 1f)
                                   : Color.Lerp(new Color(0.3f, 0.8f, 1f, 1f), new Color(1f, 0.85f, 0.3f, 1f), f);
    }

    // ===================================================================== run reset
    void ResetRun(bool demo)
    {
        foreach (var g in gaps)   if (g.tr) Destroy(g.tr.gameObject); gaps.Clear();
        foreach (var s in shards) if (s.tr) Destroy(s.tr.gameObject); shards.Clear();
        foreach (var g in ghosts) if (g.tr) Destroy(g.tr.gameObject); ghosts.Clear();

        state = State.Run;
        runTime = 0f; distScore = 0f; score = 0; extraScore = 0; comboC = 0; shardCount = 0;
        gravSign = 1; playerY = FLOORY; vy = 0f; falling = false;
        fwdSpeed = SPD_BASE; surge = 0f; boost = 0f; overdrive = false; odTimer = 0f; odFlash = 0f;
        camY = 0f;
        attract = demo; attractCd = 0.4f;
        overTimer = 0f; bannerTimer = 0f; flipQueued = false;

        // seed gaps: FIRST is on the CEILING (opposite the floor start) = a free intro pass.
        gapParity = 1;              // 1 => ceiling first
        spawnZ = 44f;
        for (int k = 0; k < 6; k++) SpawnGap();

        SetAlpha(odTint, 0f);
        comboText.text = ""; banner.text = "";
        bool portrait = camComp != null && camComp.aspect < 0.95f;
        hint.text = portrait ? "TAP to FLIP gravity\nthe void opens — flip to solid ground"
                             : "TAP / SPACE to FLIP gravity — the ground vanishes, flip to the surface that still holds you";
        hudScore.gameObject.SetActive(true); hudBest.gameObject.SetActive(true);
        PlaceRunner();
        RefreshHud();
        cam.position = new Vector3(0f, 0f, CamZ());
        cam.rotation = Quaternion.LookRotation(new Vector3(0f, 0f, 12f) - cam.position, Vector3.up);
    }

    void PlaceRunner() { runner.position = new Vector3(0f, playerY, 0f); }

    // ===================================================================== gaps
    void SpawnGap()
    {
        // surface choice: strictly alternate during warm-up; afterwards allow repeats (double-gaps)
        bool floor;
        if (runTime < 16f) floor = (gapParity % 2 == 0);
        else               floor = (Random.value < 0.5f) ? (gapParity % 2 == 0) : (Random.value < 0.5f);
        gapParity++;

        float t = runTime;
        float gapLen = Mathf.Lerp(GAP_BASE, GAP_MAX, Mathf.Clamp01(t / 80f)) + Random.Range(-0.4f, 0.9f);
        float halfLen = gapLen * 0.5f;

        // spacing (solid runway between gaps) derived from real speed so a flip is always in time
        float baseSpd = Mathf.Min(SPD_MAX, SPD_BASE + t * SPD_RAMP);
        float margin = Mathf.Lerp(1.15f, 0.42f, Mathf.Clamp01(t / 70f));
        float spacing = baseSpd * (TARC + margin);
        spawnZ += halfLen + spacing;   // leading edge sits `spacing` past the previous trailing edge

        var root = new GameObject("Gap").transform;
        float y = floor ? FLOORY : CEILY;
        int dir = floor ? -1 : 1;      // the void opens downward for a floor gap, upward for a ceiling gap

        // void slab: a dark block over the ribbon that BREAKS the glowing rim = a hole
        var voidSlab = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(voidSlab);
        voidSlab.transform.SetParent(root, false);
        voidSlab.transform.localScale = new Vector3(HALFX * 2f + 0.3f, 0.5f, gapLen);
        voidSlab.transform.localPosition = new Vector3(0f, y + dir * 0.1f, 0f);
        voidSlab.GetComponent<Renderer>().sharedMaterial = MatUnlit(VOIDCOL);

        // a receding shaft into the abyss (dark, angled away) to sell depth
        var shaft = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(shaft);
        shaft.transform.SetParent(root, false);
        shaft.transform.localScale = new Vector3(HALFX * 2f, 6f, gapLen * 0.8f);
        shaft.transform.localPosition = new Vector3(0f, y + dir * 3.1f, 0f);
        shaft.GetComponent<Renderer>().sharedMaterial = MatUnlit(new Color(0.015f, 0.015f, 0.035f));

        // glowing lip edges (leading + trailing) — the cliff you read
        Material lipMat = MatUnlit(floor ? new Color(0.35f, 0.95f, 1f) : new Color(1f, 0.5f, 0.85f));
        for (int e = -1; e <= 1; e += 2)
        {
            var lip = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(lip);
            lip.transform.SetParent(root, false);
            lip.transform.localScale = new Vector3(HALFX * 2f + 0.06f, 0.18f, 0.34f);
            lip.transform.localPosition = new Vector3(0f, y - dir * 0.02f, e * halfLen);
            lip.GetComponent<Renderer>().sharedMaterial = lipMat;
        }
        // hazard chevrons on the void face for readability
        for (int s = -1; s <= 1; s += 2)
        {
            var ch = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(ch);
            ch.transform.SetParent(root, false);
            ch.transform.localScale = new Vector3(0.5f, 0.14f, gapLen * 0.7f);
            ch.transform.localPosition = new Vector3(HALFX * 0.55f * s, y - dir * 0.03f, 0f);
            ch.GetComponent<Renderer>().sharedMaterial = MatUnlit(floor ? new Color(0.2f, 0.7f, 0.85f, 1f) : new Color(0.85f, 0.35f, 0.65f, 1f));
        }

        root.position = new Vector3(0f, 0f, spawnZ);
        var gap = new Gap { tr = root, lipMat = lipMat, z = spawnZ, halfLen = halfLen, floor = floor, leftMark = false };
        gaps.Add(gap);

        // SHARDS ride the SAFE surface (opposite the gap) across the span — reward committing to the flip
        bool safeFloor = !floor;
        float sy = (safeFloor ? FLOORY : CEILY) + (safeFloor ? 1f : -1f) * 0.62f;
        int n = 2;
        for (int i = 0; i < n; i++)
        {
            float sz = spawnZ + Mathf.Lerp(-halfLen * 0.5f, halfLen * 0.5f, n == 1 ? 0.5f : (float)i / (n - 1));
            SpawnShard(sz, sy, safeFloor);
        }
    }

    void SpawnShard(float z, float y, bool floor)
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(q); q.name = "Shard";
        q.transform.localScale = Vector3.one * 0.42f;
        q.transform.localRotation = Quaternion.Euler(45f, 0f, 45f);
        var mat = MatUnlit(new Color(1f, 0.92f, 0.4f));
        q.GetComponent<Renderer>().sharedMaterial = mat;
        q.transform.position = new Vector3(0f, y, z);
        shards.Add(new Shard { tr = q.transform, mat = mat, z = z, y = y, floor = floor, taken = false });
    }

    // ===================================================================== update
    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, MAX_DT);
        fps = Mathf.Lerp(fps, 1f / Mathf.Max(0.0001f, Time.deltaTime), 0.1f);
        if (Input.GetKeyDown(KeyCode.F1)) { showDbg = !showDbg; dbg.gameObject.SetActive(showDbg); }

        ReadInput();

        if (state == State.Over) UpdateOver(dt);
        else UpdatePlaying(dt);

        UpdateGhosts(dt);
        UpdateCamera(dt);
        UpdateFx(dt);
        ptrWasDown = ptrDown;
    }

    void ReadInput()
    {
        ptrDown = Input.GetMouseButton(0) || (Input.touchCount > 0 &&
                  Input.GetTouch(0).phase != TouchPhase.Ended && Input.GetTouch(0).phase != TouchPhase.Canceled);
        bool tap = (ptrDown && !ptrWasDown)
                 || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.UpArrow)
                 || Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.Return);
        if (tap)
        {
            if (attract && state == State.Run) ResetRun(false);
            else flipQueued = true;
        }
    }

    void UpdatePlaying(float dt)
    {
        runTime += dt;

        float baseSpd = Mathf.Min(SPD_MAX, SPD_BASE + runTime * SPD_RAMP);
        surge = Mathf.MoveTowards(surge, 0f, dt * 7f);
        fwdSpeed = baseSpd + surge + (overdrive ? 6f : 0f);
        float travel = fwdSpeed * dt;
        distScore += travel * (overdrive ? 2f : 1f);

        // resolve flip intent (autopilot in attract)
        bool wantFlip = flipQueued;
        if (attract) wantFlip = AttractWantsFlip();
        flipQueued = false;
        if (wantFlip) DoFlip();

        // integrate gravity arc
        vy += (-gravSign) * GACC * dt;
        playerY += vy * dt;
        if (playerY <= FLOORY) { playerY = FLOORY; if (vy < 0f) vy = 0f; }
        if (playerY >= CEILY)  { playerY = CEILY;  if (vy > 0f) vy = 0f; }

        // move gaps + shards toward the runner
        for (int i = gaps.Count - 1; i >= 0; i--)
        {
            var g = gaps[i];
            g.z -= travel;
            g.tr.position = new Vector3(0f, 0f, g.z);
            if (g.z < -18f) { Destroy(g.tr.gameObject); gaps.RemoveAt(i); }
        }
        while (gaps.Count < 6) SpawnGap();

        for (int i = shards.Count - 1; i >= 0; i--)
        {
            var s = shards[i];
            s.z -= travel;
            if (!s.taken)
            {
                s.tr.position = new Vector3(0f, s.y, s.z);
                s.tr.Rotate(0f, 200f * dt, 0f, Space.Self);
                // grab: on the shard's surface, at its z, and vertically near it
                bool onSurf = s.floor ? (playerY <= FLOORY + 1.4f) : (playerY >= CEILY - 1.4f);
                if (onSurf && Mathf.Abs(s.z) < 0.9f && Mathf.Abs(playerY - s.y) < 1.0f) TakeShard(s);
            }
            if (s.z < -14f) { if (s.tr) Destroy(s.tr.gameObject); shards.RemoveAt(i); }
        }

        // LETHAL: standing over a hole in the surface you're pinned to
        bool onFloor = playerY <= FLOORY + 0.06f;
        bool onCeil  = playerY >= CEILY - 0.06f;
        if (onFloor && SurfaceGapAtZero(true))  { Fall(true); return; }
        if (onCeil  && SurfaceGapAtZero(false)) { Fall(false); return; }

        LayoutRungs(distScore);

        score = Mathf.RoundToInt(distScore * 0.6f) + extraScore;
        if (score > best) { best = score; PlayerPrefs.SetInt("voidshift_best", best); PlayerPrefs.Save(); }

        if (overdrive)
        {
            odTimer -= dt;
            boost = Mathf.Clamp01(odTimer / OD_DURATION);
            if (odTimer <= 0f) { overdrive = false; boost = 0f; if (bannerTimer <= 0f) banner.text = ""; }
        }

        if (runTime > 5f && state != State.Over) hint.text = "";
        PlaceRunner();
        RefreshHud();

        if (attract && runTime > 80f) ResetRun(true);
    }

    // any gap on this surface currently spanning z=0 (lethal core, forgiving at the very lip)
    bool SurfaceGapAtZero(bool floor)
    {
        foreach (var g in gaps)
            if (g.floor == floor && Mathf.Abs(g.z) < g.halfLen - LETHAL_PAD) return true;
        return false;
    }

    void TakeShard(Shard s)
    {
        s.taken = true;
        if (s.tr) s.tr.gameObject.SetActive(false);
        comboC++; shardCount++;
        int mult = overdrive ? 2 : 1;
        int gain = (12 + Mathf.Min(comboC, 20) * 2) * mult;
        extraScore += gain;

        if (!overdrive)
        {
            boost = Mathf.Clamp01(boost + 0.11f);
            if (boost >= 1f) StartOverdrive();
        }

        int[] pent = { 0, 2, 4, 7, 9, 12, 14, 16, 19, 21, 24 };
        float semis = pent[Mathf.Min(comboC - 1, pent.Length - 1)];
        Juice.Blip(523.25f * Mathf.Pow(2f, semis / 12f), 0.09f, 0.4f);
        Juice.Pop(new Vector3(0f, s.y, 0.2f), new Color(1f, 0.95f, 0.5f), 8);
        odFlash = Mathf.Max(odFlash, 0.5f);
    }

    void DoFlip()
    {
        // CLUTCH check: are we leaving a surface with its void lip nearly under our feet?
        bool leavingFloor = gravSign > 0;   // resting toward floor => leaving the floor
        Gap near = null; float nearLead = 9999f;
        foreach (var g in gaps)
        {
            if (g.floor != leavingFloor || g.leftMark) continue;
            float lead = g.z - g.halfLen;               // leading edge z (>0 = ahead)
            if (lead > -0.4f && lead < CLUTCH_WIN && lead < nearLead) { nearLead = lead; near = g; }
        }
        if (near != null)
        {
            near.leftMark = true;
            comboC++;
            float close = Mathf.Clamp01(1f - nearLead / CLUTCH_WIN);
            int mult = overdrive ? 2 : 1;
            extraScore += (18 + Mathf.RoundToInt(close * 34f)) * mult;
            if (!overdrive) { boost = Mathf.Clamp01(boost + 0.10f + close * 0.06f); if (boost >= 1f) StartOverdrive(); }
            banner.text = "CLUTCH!"; banner.color = new Color(0.6f, 1f, 0.95f); bannerTimer = 0.5f;
            Juice.Blip(880f, 0.06f, 0.3f); Juice.Blip(1320f, 0.05f, 0.22f);
            odFlash = Mathf.Max(odFlash, 0.7f);
        }

        gravSign = -gravSign;
        Juice.Blip(gravSign > 0 ? 300f : 440f, 0.06f, 0.3f);
        if (overdrive) SpawnGhost();
        dartCore.color = gravSign > 0 ? new Color(0.2f, 0.95f, 1f) : new Color(1f, 0.4f, 0.85f);
    }

    void StartOverdrive()
    {
        overdrive = true; odTimer = OD_DURATION; boost = 1f;
        surge = Mathf.Min(9f, surge + 6f);
        banner.text = "OVERDRIVE  x2"; banner.color = new Color(1f, 0.8f, 0.3f); bannerTimer = 1.2f;
        Juice.Blip(660f, 0.14f, 0.4f); Juice.Blip(990f, 0.12f, 0.3f);
        Juice.Shake(0.25f);
        odFlash = 1.2f;
    }

    void Fall(bool floor)
    {
        state = State.Over;
        falling = true;
        overdrive = false; boost = 0f;
        if (score > best) { best = score; PlayerPrefs.SetInt("voidshift_best", best); PlayerPrefs.Save(); }
        Juice.Lose(); Juice.Shake(0.55f);
        Juice.Pop(new Vector3(0f, playerY, 0.2f), new Color(0.4f, 0.7f, 1f), 20);
        hint.text = "";
        hudScore.gameObject.SetActive(false); hudBest.gameObject.SetActive(false);
        bool portrait = camComp != null && camComp.aspect < 0.95f;
        string tail = portrait ? "\n\nTAP to run again" : "\n\nTAP / R  to run again";
        banner.text = "INTO THE VOID\nSCORE  " + score + "\nBEST  " + best + tail;
        banner.color = Color.white;
        bannerTimer = 999f;
        overTimer = 2.8f;
    }

    void UpdateOver(float dt)
    {
        // keep the runner plunging into the abyss
        if (falling)
        {
            vy += (-gravSign) * GACC * dt;
            playerY += vy * dt;
            PlaceRunner();
            // still scroll the world a touch for drama
            for (int i = gaps.Count - 1; i >= 0; i--) { var g = gaps[i]; g.z -= fwdSpeed * dt * 0.3f; g.tr.position = new Vector3(0f, 0f, g.z); }
            if (Mathf.Abs(playerY) > 26f) falling = false;
        }
        if (Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.Space) || (ptrDown && !ptrWasDown))
            ResetRun(false);
        else if (attract) { overTimer -= dt; if (overTimer <= 0f) ResetRun(true); }
        flipQueued = false;
    }

    // ---------------------------------------------------------------- idle demo autopilot
    // Be on the surface OPPOSITE the nearest approaching gap; flip to it as the gap nears.
    bool AttractWantsFlip()
    {
        if (state != State.Run) return false;
        attractCd -= Time.deltaTime;
        if (attractCd > 0f) return false;

        Gap target = null; float nz = 9999f;
        foreach (var g in gaps)
        {
            float lead = g.z - g.halfLen;
            if (lead > -0.5f && g.z < nz) { nz = g.z; target = g; }
        }
        if (target == null) return false;

        bool desiredFloor = !target.floor;           // stand opposite the gap
        bool currentFloor = gravSign > 0;
        if (desiredFloor == currentFloor) return false;

        float lead2 = target.z - target.halfLen;
        float tHit = lead2 / Mathf.Max(1f, fwdSpeed);
        if (tHit <= TARC + 0.22f) { attractCd = 0.16f; return true; }
        return false;
    }

    // ---------------------------------------------------------------- after-image trail
    void SpawnGhost()
    {
        if (ghosts.Count > 14) return;
        var q = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(q); q.name = "Ghost";
        q.transform.position = runner.position;
        q.transform.rotation = dart.rotation;
        q.transform.localScale = new Vector3(0.7f, 0.5f, 1.1f);
        var mat = MatUnlit(new Color(1f, 0.8f, 0.35f, 0.5f));
        q.GetComponent<Renderer>().sharedMaterial = mat;
        ghosts.Add(new Ghost { tr = q.transform, mat = mat, life = 0.4f });
    }

    void UpdateGhosts(float dt)
    {
        for (int i = ghosts.Count - 1; i >= 0; i--)
        {
            var g = ghosts[i];
            g.life -= dt;
            g.tr.position += Vector3.back * dt * 6f;
            var c = g.mat.color; c.a = Mathf.Clamp01(g.life / 0.4f) * 0.5f; g.mat.color = c;
            if (g.life <= 0f) { Destroy(g.tr.gameObject); ghosts.RemoveAt(i); }
        }
    }

    // ---------------------------------------------------------------- camera
    float CamZ()
    {
        float aspect = Mathf.Max(0.35f, camComp != null ? camComp.aspect : 1.6f);
        return -9f - Mathf.Clamp((1.2f - aspect), 0f, 0.9f) * 4.8f;
    }

    void UpdateCamera(float dt)
    {
        if (camComp == null) return;
        AdjustHud();
        float targetFov = FOV + (overdrive ? 7f : 0f) + Mathf.Clamp((fwdSpeed - SPD_BASE) * 0.35f, 0f, 5f);
        camComp.fieldOfView = Mathf.Lerp(camComp.fieldOfView, targetFov, dt * 3f);

        float followY = falling ? Mathf.Clamp(playerY, -6f, 6f) : playerY;
        camY = Mathf.Lerp(camY, followY * 0.16f, 1f - Mathf.Exp(-dt * 6f));
        Vector3 want = new Vector3(0f, camY, CamZ());
        cam.position = Vector3.SmoothDamp(cam.position, want, ref camVel, 0.12f);
        Quaternion look = Quaternion.LookRotation(new Vector3(0f, followY * 0.2f, 12f) - cam.position, Vector3.up);
        cam.rotation = look;
        if (shakeT > 0.001f)
        {
            shakeT = Mathf.Lerp(shakeT, 0f, dt * 9f);
            cam.rotation = look * Quaternion.Euler(Random.insideUnitSphere * shakeT * 2f);
        }
    }

    // ---------------------------------------------------------------- fx + hud
    void UpdateFx(float dt)
    {
        if (odFlash > 0f) odFlash = Mathf.Max(0f, odFlash - dt * 2.2f);

        if (dart != null)
        {
            float pitch = -Mathf.Atan2(vy, Mathf.Max(6f, fwdSpeed)) * Mathf.Rad2Deg * 0.8f;
            float spin = overdrive ? Time.time * 220f : 0f;
            dart.localRotation = Quaternion.Slerp(dart.localRotation,
                Quaternion.Euler(pitch, 0f, spin), 1f - Mathf.Exp(-dt * 12f));
        }

        float fl = gravSign > 0 ? 1f : 0.5f, cl = gravSign > 0 ? 0.5f : 1f;
        if (floorRailMat != null) floorRailMat.color = new Color(0.10f, 0.72f, 0.95f) * fl;
        if (ceilRailMat  != null) ceilRailMat.color  = new Color(0.95f, 0.28f, 0.72f) * cl;

        float targetA = (overdrive && state != State.Over) ? 0.08f + Mathf.Sin(Time.time * 9f) * 0.02f : 0f;
        var otr = odTint.GetComponent<Renderer>();
        SetAlpha(odTint, Mathf.MoveTowards(otr.sharedMaterial.color.a, targetA, dt * 1.2f));

        if (comboC >= 2 && state != State.Over)
        {
            bool portrait = camComp != null && camComp.aspect < 0.95f;
            comboText.text = (overdrive ? "OVERDRIVE x2  ·  " : "") + "CHAIN x" + comboC;
            comboText.color = overdrive ? new Color(1f, 0.82f, 0.32f) : new Color(0.8f, 1f, 0.95f);
            comboText.characterSize = ((portrait ? 0.05f : 0.078f) + odFlash * 0.028f) * hudScale;
        }
        else comboText.text = "";

        if (bannerTimer > 0f && bannerTimer < 900f && state != State.Over)
        {
            bannerTimer -= dt;
            if (bannerTimer <= 0f) banner.text = "";
        }

        if (showDbg)
            dbg.text = string.Format(
                "fps {0:00}  state {1}  attract {2}\nspd {3:0.0} (surge {4:0.0})  grav {5}  y {6:0.00} vy {7:0.0}\nboost {8:0.00}  OD {9}  chain {10}  shards {11}\nscore {12}  gaps {13}  shardsLive {14}",
                fps, state, attract, fwdSpeed, surge, gravSign, playerY, vy,
                boost, overdrive, comboC, shardCount, score, gaps.Count, shards.Count);
    }

    void RefreshHud()
    {
        if (hudScore) hudScore.text = "SCORE  " + score + "\nSPD  " + Mathf.RoundToInt(fwdSpeed * 3.6f) + " km/h";
        if (hudBest) hudBest.text = "BEST\n" + best;
    }

    void SetAlpha(Transform t, float a)
    {
        var r = t.GetComponent<Renderer>();
        if (r == null) return;
        var c = r.sharedMaterial.color; c.a = a; r.sharedMaterial.color = c;
    }
}
