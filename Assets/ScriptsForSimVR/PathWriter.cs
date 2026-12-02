using System.Collections.Generic;
using UnityEngine;

// PathSubscriber が受信した plan の軌道を LineRenderer で表示する
// 機体オブジェクト（PathSubscriber と同じ GameObject）にアタッチして使う
public class PathWriter : MonoBehaviour
{
    [Header("表示設定")]
    [Tooltip("plan の軌道を表示するかどうか")]
    public bool ShowPath = true;
    [Tooltip("PlayMode で表示する")]
    public bool ShowInPlayMode = true;
    [Tooltip("PreviewAndPlay で表示する")]
    public bool ShowInPreviewAndPlay = true;

    [Header("高さ設定")]
    [Tooltip("軌道の高さを地形に合わせる")]
    public bool FollowTerrain = true;
    [Tooltip("地形からの浮かせ量 (m)")]
    public float HeightAboveTerrain = 0.2f;

    [Header("線の見た目")]
    public float LineWidth = 0.2f;
    public Color StartColor = Color.red;
    public Color EndColor = Color.green;

    [Header("通過済み区間の消去")]
    [Tooltip("実機が通過した部分の plan を消していく")]
    public bool EraseTraveledPath = true;
    [Tooltip("実機が経路からこの距離 (m, 水平) 以内にいるときだけ進捗を進める")]
    public float EraseMaxDistance = 3.0f;
    [Tooltip("進捗の探索範囲（現在の進捗から先の距離, m）。経路が交差・往復していても先の区間に飛ばないようにする")]
    public float SearchAheadDistance = 10.0f;
    [Tooltip("現在、経路上のどこまで通過したか（区間インデックス）")]
    public int ProgressIndex = 0;

    [Header("位置オフセット")]
    public float offset_x = 0;
    public float offset_y = 0;
    public float offset_z = 0;

    [Tooltip("PathSubscriber を持つオブジェクト（空なら自身）")]
    public GameObject SubscriberObject;
    public List<Vector3> path_list = new List<Vector3>();

    LineRenderer lineRenderer;
    GameObject lineObject;
    GameObject Reference;
    PathSubscriber PathSub;
    ModeSelector mode;
    FieldMainManager FieldManager;
    PoseSubscriber MachinePose;

    // 通過済み判定用
    readonly List<Vector3> lastPathPoints = new List<Vector3>();
    float progressT = 0f;          // ProgressIndex 区間内の位置 (0..1)
    bool progressInitialized = false;

    void Start()
    {
        if (SubscriberObject == null) SubscriberObject = gameObject;
        PathSub = SubscriberObject.GetComponent<PathSubscriber>();
        MachinePose = SubscriberObject.GetComponent<PoseSubscriber>();

        GameObject selector = GameObject.Find("FieldManager");
        if (selector != null)
        {
            mode = selector.GetComponent<ModeSelector>();
            FieldManager = selector.GetComponent<FieldMainManager>();
        }
        Reference = GameObject.Find("MapReferencePoint");

        // 機体の Transform の影響を受けないよう、ワールド座標で描く専用オブジェクトを作る
        lineObject = new GameObject(name + "_PlanPath");
        lineRenderer = lineObject.AddComponent<LineRenderer>();
        lineRenderer.useWorldSpace = true;
        lineRenderer.positionCount = 0;
        lineRenderer.material = new Material(Shader.Find("Sprites/Default"));
        ApplyLineStyle();
    }

    void OnDestroy()
    {
        if (lineObject != null) Destroy(lineObject);
    }

    void OnDisable()
    {
        if (lineRenderer != null) lineRenderer.enabled = false;
    }

    void Update()
    {
        bool visible = ShowPath && IsTargetMode()
                       && PathSub != null && PathSub.PathPoints.Count >= 2;
        lineRenderer.enabled = visible;
        if (!visible) return;

        ApplyLineStyle();
        if (PathChanged(PathSub.PathPoints)) ResetProgress();
        WritePath(PathSub.PathPoints);
    }

    // 新しい plan を受信したか（同じ内容の再送なら進捗は維持する）
    bool PathChanged(List<Vector3> points)
    {
        bool changed = points.Count != lastPathPoints.Count;
        if (!changed)
        {
            for (int i = 0; i < points.Count; i++)
            {
                if ((points[i] - lastPathPoints[i]).sqrMagnitude > 1e-6f) { changed = true; break; }
            }
        }
        if (changed)
        {
            lastPathPoints.Clear();
            lastPathPoints.AddRange(points);
        }
        return changed;
    }

    void ResetProgress()
    {
        ProgressIndex = 0;
        progressT = 0f;
        progressInitialized = false;
    }

    Vector3 GetMachinePosition()
    {
        // PoseSubscriber があれば受信した実機位置を使う（ChengePositionSW が false でも有効）
        if (MachinePose != null && MachinePose.MapMachinePosition != Vector3.zero)
            return MachinePose.MapMachinePosition;
        return SubscriberObject.transform.position;
    }

    // 実機位置を経路に投影し、進捗（ProgressIndex, progressT）を前方向にだけ進める
    void UpdateProgress(List<Vector3> pts)
    {
        if (pts.Count < 2) return;
        Vector3 m = GetMachinePosition();
        m.y = 0f;

        // 初回は経路全体から、以降は現在の進捗から SearchAheadDistance 先までを探す
        int start = progressInitialized ? ProgressIndex : 0;
        float bestDist = float.MaxValue;
        int bestSeg = -1;
        float bestT = 0f;
        float traveled = 0f;

        for (int i = start; i < pts.Count - 1; i++)
        {
            Vector3 a = pts[i]; a.y = 0f;
            Vector3 b = pts[i + 1]; b.y = 0f;
            Vector3 ab = b - a;
            float len2 = ab.sqrMagnitude;
            float t = len2 > 1e-8f ? Mathf.Clamp01(Vector3.Dot(m - a, ab) / len2) : 0f;
            // 現在の区間では後戻りしない
            if (progressInitialized && i == ProgressIndex) t = Mathf.Max(t, progressT);

            float d = Vector3.Distance(m, a + ab * t);
            if (d < bestDist) { bestDist = d; bestSeg = i; bestT = t; }

            if (progressInitialized)
            {
                traveled += Mathf.Sqrt(len2);
                if (traveled > SearchAheadDistance) break;
            }
        }

        if (bestSeg < 0 || bestDist > EraseMaxDistance) return; // 経路から離れているときは進めない

        ProgressIndex = bestSeg;
        progressT = bestT;
        progressInitialized = true;
    }

    bool IsTargetMode()
    {
        if (mode == null) return true;
        if (mode.WhichMode == ModeSelector.ModeOption.PlayMode) return ShowInPlayMode;
        if (mode.WhichMode == ModeSelector.ModeOption.PreviewAndPlay) return ShowInPreviewAndPlay;
        return false;
    }

    void ApplyLineStyle()
    {
        lineRenderer.startWidth = LineWidth;
        lineRenderer.endWidth = LineWidth;
        lineRenderer.startColor = StartColor;
        lineRenderer.endColor = EndColor;
    }

    void WritePath(List<Vector3> PathPoints)
    {
        path_list.Clear();
        Vector3 refPos = Reference != null ? Reference.transform.position : Vector3.zero;
        Vector3 offset = new Vector3(offset_x, offset_y, offset_z);
        Terrain terrain = FieldManager != null ? FieldManager.terrain : null;

        // まずワールド座標の経路を作る
        var world = new List<Vector3>(PathPoints.Count);
        foreach (Vector3 p in PathPoints) world.Add(p + refPos + offset);

        int first = 0;
        Vector3? head = null;
        if (EraseTraveledPath)
        {
            UpdateProgress(world);
            if (progressInitialized)
            {
                // 実機の投影点から先だけを描く
                first = ProgressIndex + 1;
                head = Vector3.Lerp(world[ProgressIndex], world[ProgressIndex + 1], progressT);
            }
        }

        if (head.HasValue) path_list.Add(head.Value);
        for (int i = first; i < world.Count; i++) path_list.Add(world[i]);

        if (FollowTerrain && terrain != null)
        {
            for (int i = 0; i < path_list.Count; i++)
            {
                Vector3 pos = path_list[i];
                pos.y = terrain.SampleHeight(pos) + terrain.transform.position.y + HeightAboveTerrain + offset_y;
                path_list[i] = pos;
            }
        }

        lineRenderer.positionCount = path_list.Count;
        lineRenderer.SetPositions(path_list.ToArray());
    }
}
