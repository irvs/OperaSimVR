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

    void Start()
    {
        if (SubscriberObject == null) SubscriberObject = gameObject;
        PathSub = SubscriberObject.GetComponent<PathSubscriber>();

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
        WritePath(PathSub.PathPoints);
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

        foreach (Vector3 p in PathPoints)
        {
            Vector3 pos = p + refPos + offset;
            if (FollowTerrain && terrain != null)
            {
                pos.y = terrain.SampleHeight(pos) + terrain.transform.position.y + HeightAboveTerrain + offset_y;
            }
            path_list.Add(pos);
        }

        lineRenderer.positionCount = path_list.Count;
        lineRenderer.SetPositions(path_list.ToArray());
    }
}
