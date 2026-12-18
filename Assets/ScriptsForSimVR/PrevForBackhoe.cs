using System.Collections.Generic;
using UnityEngine;
using System;///for evaluate///

public class PrevForBackhoe : MonoBehaviour
{
    FieldMainManager FieldManager;
    PathJointSubscriber JointPathPlanSubscriber;
    private List<(List<double> joints, double time)> PlanPosition = new List<(List<double>, double)>();
    public List<(DateTime time, float[] angles)> PlanJointAngle;///for evaluate///


    // 関節角の履歴
    public float PreviewTime =3.0f;       // 何秒後を予測するか
    GameObject Excavator;
    public GameObject SubscriberObject;
    // 各関節のオブジェクト
    Transform SwingObject;
    Transform BoomObject;
    Transform ArmObject;
    Transform BucketObject;

    // オフセット
    public float OffsetSwing;
    public float OffsetBoom;
    public float OffsetArm;
    public float OffsetBucket;

    private double playbackStartTime = -1;

    [Header("評価用 (読み取り専用)")]
    [Tooltip("プレビューに関節角を適用したことがあるか")]
    public bool HasPreviewJoints;
    [Tooltip("現在プレビューに適用している関節角 (rad, トピックと同じ定義: swing, boom, arm, bucket)")]
    public double[] PreviewJoints = new double[4];
    [Tooltip("現在表示している計画点の time_from_start (s)")]
    public double PreviewPlanTime;

    // 再生経過時間に対して何秒先の計画点を表示しているか
    public double LeadTime => PreviewTime - 1.0;


    void Start()
    {
        Excavator = this.gameObject;
        SwingObject = Excavator.transform.Find("base_link/body_link");
        BoomObject = Excavator.transform.Find("base_link/body_link/boom_link");
        ArmObject = Excavator.transform.Find("base_link/body_link/boom_link/arm_link");
        BucketObject = Excavator.transform.Find("base_link/body_link/boom_link/arm_link/bucket_link");

        var selector = GameObject.Find("FieldManager");
        JointPathPlanSubscriber = SubscriberObject.GetComponent<PathJointSubscriber>();
        FieldManager = selector.GetComponent<FieldMainManager>();   

        PlanJointAngle = new List<(DateTime, float[])>();
    }

    void Update()
    {
        PlanPosition = JointPathPlanSubscriber.JointPositions;

        if (PlanPosition == null || PlanPosition.Count == 0)
            return;

        // 受信開始: time=0 で軌道リセット
        if (JointPathPlanSubscriber.Obtained == true)
        {
            JointPathPlanSubscriber.Obtained = false;
            playbackStartTime = Time.timeAsDouble;
        }

        if (playbackStartTime < 0)
            playbackStartTime = Time.timeAsDouble;

        // 現在の経過時間
        double elapsed = Time.timeAsDouble - playbackStartTime;

        // ここが重要！
        double previewTime = elapsed + LeadTime;

        // previewTime に最も近いステップを探す
        int previewIndex = FindPreviewIndex(previewTime);

        if (previewIndex < 0 || previewIndex >= PlanPosition.Count)
            return;

        var pt = PlanPosition[previewIndex];

        ApplyJointAngles(pt.joints);

        for (int i = 0; i < 4 && i < pt.joints.Count; i++) PreviewJoints[i] = pt.joints[i];
        PreviewPlanTime = pt.time;
        HasPreviewJoints = true;
    }

    void ApplyJointAngles(List<double> joints)
    {
        // ラジアン→度に変換
        float swingDeg = -(float)(joints[0] * Mathf.Rad2Deg - OffsetSwing);
        float boomDeg = (float)(joints[1] * Mathf.Rad2Deg - OffsetBoom);
        float armDeg = (float)(joints[2] * Mathf.Rad2Deg - OffsetArm);
        float bucketDeg = (float)(joints[3] * Mathf.Rad2Deg - OffsetBucket);

        SwingObject.localRotation = Quaternion.Euler(0, swingDeg, 0);
        BoomObject.localRotation = Quaternion.Euler(boomDeg, 0, 0);
        ArmObject.localRotation = Quaternion.Euler(armDeg, 0, 0);
        BucketObject.localRotation = Quaternion.Euler(bucketDeg, 0, 0);

        PlanJointAngle.Add((DateTime.UtcNow, new float[] { (float)joints[0], (float)joints[1] - OffsetSwing * (Mathf.PI / 180), (float)joints[2], (float)joints[3] }));
    }

    int FindPreviewIndex(double previewTime)
    {
        for (int i = 0; i < PlanPosition.Count; i++)
        {
            if (PlanPosition[i].time >= previewTime)
                return i;
        }
        return PlanPosition.Count - 1;  // 最後のフレーム
    }
}
