using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using System;///for evaluate///

public class PreviewForCruise : MonoBehaviour
{
    [Header("予測設定")]
    public float PredictTime = 2.0f; // t秒後の位置を表示
    public float historyDuration = 2.0f; // 過去2秒で速度計算
    public float historyInterval = 0.5f;  // 0.5秒ごとに位置を記録
    public bool Reset;

    [Header("回転設定")]
    [Tooltip("モデルの前方向が+Zでない場合の補正角 (deg)")]
    public float RotationOffsetY = 0f;
    [Tooltip("接線を求める際に前後へ進む距離 (m)")]
    public float TangentLookDistance = 1.0f;
    [Tooltip("回転の追従速度 (0で即時)")]
    public float RotationSmoothing = 8f;
    public List<(DateTime time, Vector3 position)> PlanPositon;///for evaluate///

    [Header("関節設定")]
    [Tooltip("DumpVesselSubscriber の AngleOfSwing / AngleOfVessel をプレビューモデルに反映する")]
    public bool CopyJointFromMachine = true;

    // ---------------------------
    // 内部オブジェクト
    // ---------------------------
    GameObject targetObject;
    GameObject SelectorObject;
    GameObject Reference;
    public GameObject SubscriberObject;
    ModelIdentifier ModelIdentifier;
    FieldMainManager FieldManager;
    PoseSubscriber MachinePoseSubscriber;
    PathSubscriber PathSub;
    ModeSelector mode;

    // 関節反映用 (実機の角度取得元 / プレビュー側の関節)
    DumpVesselSubscriber MachineVessel;
    Transform previewSwing, previewVessel;

    // ---------------------------
    // 過去位置記録用
    // ---------------------------
    private class TimedPos
    {
        public Vector3 pos;
        public float time;
    }
    List<TimedPos> history = new List<TimedPos>();
    private float timer = 0f;

    void Start()
    {
        SelectorObject = GameObject.Find("FieldManager");
        Reference = GameObject.Find("MapReferencePoint");
        targetObject = this.gameObject;
        mode = SelectorObject.GetComponent<ModeSelector>();

        ModelIdentifier = SubscriberObject.GetComponent<ModelIdentifier>();
        MachinePoseSubscriber = SubscriberObject.GetComponent<PoseSubscriber>();
        PathSub = SubscriberObject.GetComponent<PathSubscriber>();

        FieldManager = SelectorObject.GetComponent<FieldMainManager>();
        PlanPositon = new List<(DateTime, Vector3)>();///for evaluate///

        // 実機の DumpVesselSubscriber が動かしている関節と同名の関節をプレビュー側から探す
        MachineVessel = SubscriberObject.GetComponent<DumpVesselSubscriber>();
        if (MachineVessel != null)
        {
            if (MachineVessel.SwingObject != null)
                previewSwing = FindChildRecursive(transform, MachineVessel.SwingObject.name);
            if (MachineVessel.VesselObject != null)
                previewVessel = FindChildRecursive(transform, MachineVessel.VesselObject.name);
        }
    }

    // ---------------------------
    // DumpVesselSubscriber が受信した旋回角・荷台角を、同じ計算式でプレビューモデルに反映
    // ---------------------------
    void CopyJoints()
    {
        if (MachineVessel == null) return;

        float swing = MachineVessel.AngleOfSwing;
        float vesselAngle = MachineVessel.AngleOfVessel;
        Quaternion root = transform.rotation;
        Vector3 rootEuler = root.eulerAngles;

        if (MachineVessel.JointSelection == DumpVesselSubscriber.JointOption.SwingAndVessel)
        {
            if (MachineVessel.AddOrRemove)
            {
                if (previewSwing != null)
                    previewSwing.rotation = root * Quaternion.Euler(rootEuler.x, swing, rootEuler.z);
                if (previewVessel != null)
                    previewVessel.rotation = root * Quaternion.Euler(vesselAngle, swing, rootEuler.z);
            }
            else
            {
                if (previewSwing != null)
                    previewSwing.rotation = Quaternion.Inverse(root) * Quaternion.Euler(rootEuler.x, swing, rootEuler.z);
                if (previewVessel != null)
                    previewVessel.rotation = Quaternion.Inverse(root) * Quaternion.Euler(vesselAngle, swing, rootEuler.z);
            }
        }
        else if (MachineVessel.JointSelection == DumpVesselSubscriber.JointOption.VesselOnly)
        {
            if (previewVessel != null)
                previewVessel.rotation = root * Quaternion.Euler(vesselAngle, swing, rootEuler.z);
        }
    }

    static Transform FindChildRecursive(Transform parent, string childName)
    {
        foreach (Transform child in parent)
        {
            if (child.name == childName) return child;
            Transform found = FindChildRecursive(child, childName);
            if (found != null) return found;
        }
        return null;
    }

    void Update()
    {
        if (PathSub == null || PathSub.PathPoints.Count < 2) return;

        Vector3 currentPos = MachinePoseSubscriber.MapMachinePosition;

        // ---------------------------
        // 0.5秒ごとに過去位置を記録
        // ---------------------------
        timer += Time.deltaTime;
        if (timer >= historyInterval)
        {
            timer -= historyInterval;
            history.Add(new TimedPos { pos = currentPos, time = Time.time });
            history.RemoveAll(h => Time.time - h.time > historyDuration);
        }

        // ---------------------------
        // 過去2秒間の平均速度を計算
        // ---------------------------
        float speed = CalcSmoothedSpeed();
        float predictedDistance = speed * PredictTime;

        // ---------------------------
        // 経路上で現在位置に最も近い点を探す
        // ---------------------------
        int closestIndex = GetClosestPointIndex(currentPos - Reference.transform.position, PathSub.PathPoints);

        // ---------------------------
        // t秒後の未来位置（経路上）インデックスを計算
        // ---------------------------
        int previewIndex = GetPreviewIndex(closestIndex, PathSub.PathPoints, predictedDistance);

        // ---------------------------
        // Unity座標系に変換
        // ---------------------------
        Vector3 previewPos = PathSub.PathPoints[previewIndex] + Reference.transform.position;

        // ---------------------------
        // Terrain 高さを反映
        // ---------------------------
        float yHeight = FieldManager.terrain.SampleHeight(previewPos)
                       + FieldManager.terrain.transform.position.y
                       + ModelIdentifier.Offset_y;
        previewPos.y = yHeight;

        if (mode.WhichMode == ModeSelector.ModeOption.PreviewAR){previewPos.y = yHeight + 10000f;}

        // ---------------------------
        // モデルを未来位置に移動
        // ---------------------------
        targetObject.transform.position = previewPos;

        // ---------------------------
        // 経路の接線方向を向くように回転
        // ---------------------------
        Vector3 tangent = GetPathTangent(previewIndex, PathSub.PathPoints);
        if (tangent.sqrMagnitude > 1e-6f)
        {
            Quaternion targetRot = Quaternion.LookRotation(tangent, Vector3.up)
                                 * Quaternion.Euler(0f, RotationOffsetY, 0f);
            targetObject.transform.rotation = (RotationSmoothing > 0f)
                ? Quaternion.Slerp(targetObject.transform.rotation, targetRot,
                                   1f - Mathf.Exp(-RotationSmoothing * Time.deltaTime))
                : targetRot;
        }

        // ---------------------------
        // 関節角度を実機と同じにする
        // ---------------------------
        if (CopyJointFromMachine) CopyJoints();

        PlanPositon.Add(
           (DateTime.UtcNow, new Vector3 (previewPos.x, previewPos.y, previewPos.z))
       );///for evaluate///

        // ---------------------------
        // Reset 処理
        // ---------------------------
        if (Reset)
        {
            Reset = false;
            PathSub.PathPoints.Clear();
        }
    }

    // ---------------------------
    // 過去2秒間の平均速度を計算
    // ---------------------------
    float CalcSmoothedSpeed()
    {
        if (history.Count < 2) return 0f;

        Vector3 oldest = history[0].pos;
        Vector3 newest = history[history.Count - 1].pos;
        float dt = history[history.Count - 1].time - history[0].time;
        if (dt <= 0f) return 0f;

        float dist = Vector3.Distance(newest, oldest);
        return dist / dt; // m/s
    }

    // ---------------------------
    // 経路で最も近い点を探す
    // ---------------------------
    int GetClosestPointIndex(Vector3 currentPos, List<Vector3> path)
    {
        float minDist = float.MaxValue;
        int index = 0;

        for (int i = 0; i < path.Count; i++)
        {
            float d = Vector3.Distance(currentPos, path[i]);
            if (d < minDist)
            {
                minDist = d;
                index = i;
            }
        }
        return index;
    }

    // ---------------------------
    // 指定距離だけ経路上を進んだ点のインデックスを返す
    // ---------------------------
    int GetPreviewIndex(int startIndex, List<Vector3> path, float distance)
    {
        float accumulated = 0f;

        for (int i = startIndex; i < path.Count - 1; i++)
        {
            accumulated += Vector3.Distance(path[i], path[i + 1]);
            if (accumulated >= distance)
                return i + 1;
        }

        return path.Count - 1; // 経路の最後
    }

    // ---------------------------
    // 指定インデックスにおける経路の接線（水平面）を返す
    // 前後に TangentLookDistance だけ離れた点を使い、点の密集やノイズに強くする
    // ---------------------------
    Vector3 GetPathTangent(int index, List<Vector3> path)
    {
        Vector3 center = path[index];

        // 後方の点
        int back = index;
        while (back > 0 && HorizontalDistance(path[back], center) < TangentLookDistance) back--;

        // 前方の点
        int fwd = index;
        while (fwd < path.Count - 1 && HorizontalDistance(path[fwd], center) < TangentLookDistance) fwd++;

        Vector3 dir = path[fwd] - path[back];
        dir.y = 0f;
        return dir.normalized;
    }

    static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }
}
