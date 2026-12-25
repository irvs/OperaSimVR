﻿using System.Collections.Generic;
using UnityEngine;
using System;///for evaluate///

public class PrevForBackhoe : MonoBehaviour
{
    FieldMainManager FieldManager;
    PathJointSubscriber JointPathPlanSubscriber;
    JointSubscriber MachineJoints;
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

    [Header("物理挙動を考慮した予測 (false で従来方式)")]
    [Tooltip("実機の関節角から計画上の進み具合を推定し、発進遅れ・加減速・関節の速度上限・計画からのずれを考慮して LeadTime 秒後の姿勢を予測する。" +
             "false なら従来どおり、受信からの経過時間 + LeadTime の計画点を表示する")]
    public bool UsePhysicsPrediction = true;
    [Tooltip("確認用: 物理挙動を考慮した予測で表示しているか (実機の関節角を受信できないときは従来方式)")]
    public bool UsingPhysicsPrediction;
    [Tooltip("この時間 (s) 実機の関節角が届かなければ受信できていないとみなし、従来方式に戻る")]
    public float JointTimeout = 1.0f;
    [Tooltip("関節角が届かないとき、推定で先に進める時間の上限 (s)")]
    public float MaxExtrapolationTime = 0.5f;

    [Header("計画上の進み具合 (実機が計画のどこまで進んだか)")]
    [Tooltip("実機の関節角に最も近い計画点を探す範囲: 前回の推定から戻る側 (s, 計画の時刻)")]
    public float ProgressSearchBack = 0.5f;
    [Tooltip("同じく進む側 (s, 計画の時刻)")]
    public float ProgressSearchAhead = 3.0f;
    [Tooltip("推定の連続性の重み (rad / s)。計画の関節角がほとんど変わらない区間で推定が飛ばないよう、予想どおりの進み具合を優先する")]
    public float ProgressPriorWeight = 0.01f;
    [Tooltip("進み具合の速さ (計画の時刻 / 実時間) を求める窓 (s)")]
    public float ProgressRateWindow = 1.0f;
    [Tooltip("実機が計画をたどる速さ (計画の時刻 / 実時間)。1 で計画どおり。LearnProgressRate が true なら実測から更新される")]
    public float ProgressRate = 0.7f;
    [Tooltip("計画をたどる速さを、動いている間の実測から学習する")]
    public bool LearnProgressRate = true;
    [Tooltip("計画をたどる速さの学習の時定数 (s)")]
    public float ProgressRateLearnTimeConstant = 10f;
    [Tooltip("計画をたどる速さの下限・上限")]
    public float MinProgressRate = 0.2f;
    public float MaxProgressRate = 1.5f;
    [Tooltip("計画をたどる速さが今の値から ProgressRate に移るまでの時定数 (s)。油圧の立ち上がり・止まるまでの遅れ")]
    public float RateTimeConstant = 0.5f;

    [Header("似た計画のたどる速さを覚えて使う")]
    [Tooltip("実機が計画をたどる速さは一定ではなく、計画の中の位置によって 0.3〜1.4 倍と大きく変わり、途中で止まって待つこともある。この変わり方は同じような計画では毎回ほぼ同じなので、" +
             "実行し終えた計画ごとに「動き出してから計画の各位置に何秒で着いたか」を覚え、似た計画を受信したらそれに沿って予測する (待ち時間も含まれる)。似た計画がなければ ProgressRate で一定とみなす")]
    public bool UseRememberedRateProfile = true;
    [Tooltip("似た計画とみなす、関節角の差の上限 (deg)。計画を 8 等分した 9 点の関節角を比べる (掘る位置が少し違う程度の差は似た計画とみなす)")]
    public float PlanMatchToleranceDeg = 45f;
    [Tooltip("似た計画とみなす、計画の長さ (time_from_start の最後) の差の割合の上限")]
    [Range(0f, 1f)] public float PlanMatchDurationRatio = 0.15f;
    [Tooltip("覚えておく計画の数の上限 (古いものから忘れる)")]
    public int MaxRememberedPlans = 20;
    [Tooltip("実行し終えた計画を覚えるのに必要な、たどった割合 (計画の終点に対する進み具合)")]
    [Range(0f, 1f)] public float RememberMinCoverage = 0.8f;
    [Tooltip("確認用: 今の計画で、覚えた速さを使って予測しているか")]
    public bool UsingRememberedProfile;
    [Tooltip("確認用: 覚えている計画の数")]
    public int RememberedPlanCount;

    [Header("発進遅れ (計画受信 = 動き出しの合図とみなす)")]
    [Tooltip("計画を受信してから実機が動き出すまでの遅れ (s)。LearnStartDelay が true なら実測から更新される")]
    public float StartDelay = 0.3f;
    [Tooltip("発進遅れを、毎回の受信から学習する")]
    public bool LearnStartDelay = true;
    [Tooltip("いずれかの関節が受信時からこの角度 (deg) 動いたら、動き出したとみなす")]
    public float StartMoveThresholdDeg = 1.0f;
    [Tooltip("受信時に関節がこの速さ (deg/s) 以上で動いていれば、動作中の計画し直しとみなして発進遅れを置かない")]
    public float MovingJointSpeedDeg = 3.0f;
    [Tooltip("予測した発進時刻からこの時間 (s) が過ぎても動き出さなければ、実機はこの計画を実行しないとみなし、プレビューを実機に重ねる" +
             "（実機が計画を実行せず、同じ計画が再送される場合など）")]
    public float StartGiveUpTime = 2.0f;
    [Tooltip("確認用: 動き出さないので、この計画の実行を見込むのをやめたか")]
    public bool StartGivenUp;

    [Header("関節の速度上限 (油圧の流量による制限) [swing, boom, arm, bucket]")]
    [Tooltip("各関節の最大角速度 (deg/s)。計画がこれより速い動きを求める区間では、実機は計画より遅れるとみなす。LearnMaxJointSpeed が true なら実測から更新される")]
    public float[] MaxJointSpeedDeg = { 35f, 30f, 35f, 75f };
    [Tooltip("各関節の最大角速度を、実測の最大値がこれを超えたときに引き上げる。" +
             "下げる方向には学習しない（油圧の応答の遅れで山が低く出るのを、速度上限と取り違えて下げすぎるため）")]
    public bool LearnMaxJointSpeed = true;

    [Header("計画からのずれ")]
    [Tooltip("実機の関節角と計画とのずれを、予測にも引き継ぐ割合 (0 で引き継がない)")]
    [Range(0f, 1f)] public float DeviationGain = 1.0f;
    [Tooltip("引き継いだずれが小さくなる時定数 (s)。実機は計画に追い付こうとするので、先ほど小さくする")]
    public float DeviationRecoverTime = 2.0f;
    [Tooltip("計画を最後までたどり終え、実機が止まっているときは、ずれを小さくせずにそのまま引き継ぐ (プレビューを実機に重ねる)。" +
             "実機は計画の終点との差を残したまま止まるので、小さくすると停止中も一定のずれが残る")]
    public bool HoldDeviationWhenFinished = true;
    [Tooltip("計画の終点からこの時間 (s, 計画の時刻) 以内まで進んでいれば、たどり終えたとみなす")]
    public float FinishedProgressMargin = 0.2f;
    [Tooltip("残りの計画で、どの関節もこの角度 (deg) 未満しか動かないなら、たどり終えたとみなす（実機は計画の終わりの小さな動きを省いて止まることがある）")]
    public float FinishedRemainingDeg = 2.0f;
    [Tooltip("ずれを引き継ぐ割合を切り替えるときの時定数 (s)。表示が跳ばないようにする")]
    public float HoldBlendTime = 0.3f;

    [Header("確認用 (物理挙動を考慮した予測)")]
    [Tooltip("実機が今いる計画上の時刻 (s)")]
    public float EstimatedProgress;
    [Tooltip("実測した、計画をたどる速さ")]
    public float MeasuredProgressRate;
    [Tooltip("今回の計画で実機が動き出したか")]
    public bool Started;
    [Tooltip("予測の間に、速度上限で計画より遅れるとみなした関節 (-1: なし, 0: swing, 1: boom, 2: arm, 3: bucket)")]
    public int LimitingJoint = -1;
    [Tooltip("計画をたどり終えて止まっているので、ずれを小さくせずに引き継いでいるか")]
    public bool HoldingDeviation;

    [Header("評価用 (読み取り専用)")]
    [Tooltip("プレビューに関節角を適用したことがあるか")]
    public bool HasPreviewJoints;
    [Tooltip("現在プレビューに適用している関節角 (rad, トピックと同じ定義: swing, boom, arm, bucket)")]
    public double[] PreviewJoints = new double[4];
    [Tooltip("現在表示している計画点の time_from_start (s)")]
    public double PreviewPlanTime;

    // 再生経過時間に対して何秒先の計画点を表示しているか (物理挙動を考慮した予測でも、この時間だけ先を予測する)
    public double LeadTime => PreviewTime - 1.0;

    // ---------------------------
    // 物理挙動を考慮した予測の内部状態
    // ---------------------------
    const int NJ = 4;
    double planRxTime = -1;          // 計画を受信した時刻
    double lastJointSampleTime = -1; // 最後に取り込んだ実機の関節角の時刻
    double progressSampleTime = -1;  // EstimatedProgress を求めた関節角の時刻
    bool fullSearch;
    float holdBlend;                 // 0: ずれを小さくしていく 〜 1: そのまま引き継ぐ
    double lastLearnTime = -1;       // 前回学習した関節角の時刻                 // 次の進み具合の推定は計画全体から探す (途中から使い始めたとき)
    readonly double[] machineQ = new double[NJ];  // 最後に取り込んだ実機の関節角 (rad)
    readonly double[] deviation = new double[NJ]; // 実機 − 計画 (rad)
    readonly List<(double time, float s)> progressHistory = new List<(double, float)>();
    readonly List<(double time, double[] q)> jointHistory = new List<(double, double[])>();
    readonly double[] tmpA = new double[NJ], tmpB = new double[NJ], tmpC = new double[NJ];

    // 発進遅れの学習用
    bool startArmed;                  // 受信時に止まっていた (動き出しの時刻を測る)
    readonly double[] rxQ = new double[NJ];
    readonly List<float> observedStartDelays = new List<float>();

    // 速度上限の学習用 (計画ごと)
    readonly float[] observedPeakSpeed = new float[NJ];   // 実測の最大角速度 (deg/s)
    readonly float[] demandedPeakSpeed = new float[NJ];   // 計画が ProgressRate で求める最大角速度 (deg/s)
    bool peakValid;
    readonly List<float>[] observedMaxSpeeds = { new List<float>(), new List<float>(), new List<float>(), new List<float>() };
    const int LearnHistorySize = 9;   // 直近この回数の観測の中央値を使う

    void Start()
    {
        Excavator = this.gameObject;
        SwingObject = Excavator.transform.Find("base_link/body_link");
        BoomObject = Excavator.transform.Find("base_link/body_link/boom_link");
        ArmObject = Excavator.transform.Find("base_link/body_link/boom_link/arm_link");
        BucketObject = Excavator.transform.Find("base_link/body_link/boom_link/arm_link/bucket_link");

        var selector = GameObject.Find("FieldManager");
        JointPathPlanSubscriber = SubscriberObject.GetComponent<PathJointSubscriber>();
        MachineJoints = SubscriberObject.GetComponent<JointSubscriber>();
        FieldManager = selector.GetComponent<FieldMainManager>();

        PlanJointAngle = new List<(DateTime, float[])>();
        if (MaxJointSpeedDeg == null || MaxJointSpeedDeg.Length < NJ) MaxJointSpeedDeg = new float[] { 35f, 30f, 35f, 75f };
    }

    void Update()
    {
        PlanPosition = JointPathPlanSubscriber.JointPositions;

        if (PlanPosition == null || PlanPosition.Count == 0)
            return;

        // 受信開始: time=0 で軌道リセット
        bool newPlan = false;
        if (JointPathPlanSubscriber.Obtained == true)
        {
            JointPathPlanSubscriber.Obtained = false;
            playbackStartTime = Time.timeAsDouble;
            newPlan = true;
        }

        if (playbackStartTime < 0)
            playbackStartTime = Time.timeAsDouble;

        if (UsePhysicsPrediction && PlanPosition[0].joints.Count >= NJ && UpdatePhysics(newPlan))
        {
            UsingPhysicsPrediction = true;
            return;
        }
        UsingPhysicsPrediction = false;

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

    /// <summary>
    /// 受信した軌道計画を、受信時刻を開始時刻 (計画の time = 0) として再生したときの、今の関節角 (rad) と経過時間 (s)。
    /// 計画の終わりを過ぎたら最後の姿勢。まだ計画を受信していなければ false
    /// </summary>
    public bool TryGetReceivedPlanNow(double[] q, out double elapsed)
    {
        elapsed = 0;
        var plan = PlanPosition;
        if (plan == null || plan.Count == 0 || playbackStartTime < 0 || plan[0].joints.Count < NJ || q == null || q.Length < NJ) return false;
        elapsed = Time.timeAsDouble - playbackStartTime;
        PlanAt((float)elapsed, q);
        return true;
    }

    void ApplyJointAngles(IList<double> joints)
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

    // ===========================================================================
    // 物理挙動を考慮した予測
    //  1. 実機の関節角が届くたびに、それに最も近い計画上の時刻 s (進み具合) を探す。
    //     前回の推定の近くだけを探し、計画の関節角がほとんど変わらない区間では予想どおりの進み具合を優先する
    //  2. s の時間変化から、実機が計画をたどる速さ (計画の時刻 / 実時間) を測る。
    //     油圧ショベルは計画より遅れ、計画よりゆっくりたどることが多い (実測で約 0.65〜0.85 倍)
    //  3. 関節角を受け取った時刻から「今 + LeadTime」まで、s を次のモデルで進める
    //       ・計画を受信してから StartDelay の間は動かない (動作中の計画し直しは遅れなし)
    //       ・たどる速さは、今の値から時定数 RateTimeConstant で ProgressRate に近づく (加減速の遅れ)
    //       ・どの関節も MaxJointSpeedDeg を超えないよう、たどる速さを抑える (油圧の流量による速度上限)
    //  4. 予測姿勢 = 計画(s) + (実機 − 計画) のずれを時定数 DeviationRecoverTime で小さくしたもの
    //     (計画をたどり終えて止まっているときは、ずれを小さくしない = 実機に重ねる)
    //  発進遅れ・たどる速さ・速度上限は実測から学習する。実機の関節角を受信できないときは false (従来方式に戻る)
    // ===========================================================================
    bool UpdatePhysics(bool newPlan)
    {
        if (MachineJoints == null || MachineJoints.JointPositions == null || MachineJoints.JointPositions.Count < NJ) { planRxTime = -1; return false; }
        double now = Time.timeAsDouble;
        double sampleTime = MachineJoints.LastReceivedTime;
        if (sampleTime < 0 || now - sampleTime > JointTimeout)
        {
            planRxTime = -1;   // 再開したら、計画全体から進み具合を探し直す
            return false;
        }

        bool newSample = sampleTime != lastJointSampleTime;
        if (newSample)
        {
            lastJointSampleTime = sampleTime;
            for (int j = 0; j < NJ; j++) machineQ[j] = MachineJoints.JointPositions[j];
            var q = new double[NJ];
            Array.Copy(machineQ, q, NJ);
            jointHistory.Add((sampleTime, q));
            while (jointHistory.Count > 2 && jointHistory[1].time < sampleTime - 1.0) jointHistory.RemoveAt(0);
        }

        if (newPlan || planRxTime < 0) OnNewPlan(now, newPlan);

        if (newSample || progressSampleTime < 0)
        {
            UpdateProgress(sampleTime);
            UpdateLearning(sampleTime);
        }

        // ---------------------------
        // 関節角を受け取った時刻から 今 + LeadTime まで、進み具合を進める
        // ---------------------------
        float planEnd = (float)PlanPosition[PlanPosition.Count - 1].time;
        double tEnd = Math.Min(now, progressSampleTime + MaxExtrapolationTime) + LeadTime;
        double t = progressSampleTime;
        float s = EstimatedProgress;
        float r = Started ? Mathf.Clamp(MeasuredProgressRate, 0f, MaxProgressRate) : 0f;
        // 予定の発進時刻を大きく過ぎても動き出さなければ、この計画は実行されないとみなす
        StartGivenUp = !Started && progressSampleTime > planRxTime + StartDelay + StartGiveUpTime;
        double startTime = Started ? double.NegativeInfinity
                         : StartGivenUp ? double.PositiveInfinity
                         : Math.Max(planRxTime + StartDelay, progressSampleTime);
        float tau = Mathf.Max(0.05f, RateTimeConstant);
        const float step = 0.05f;
        LimitingJoint = -1;
        if (UsingRememberedProfile && Started && UseRememberedRateProfile)
        {
            // 似た計画で覚えた「各位置に着いた時刻」に沿って進める。今の位置に着いてから経った時間も数え、
            // 覚えた計画でその位置に止まっていた時間 (待ち時間) の分までは、同じように待つとみなす
            float tFirst = currentProfile.TimeToReach(EstimatedProgress);
            float tLast = Mathf.Max(tFirst, currentProfile.TimeToLeave(EstimatedProgress + ProgressAdvanceStep));
            float tNow = Mathf.Min(tFirst + (float)(progressSampleTime - progressReachedTime), tLast);
            s = Mathf.Clamp(currentProfile.ProgressAt(tNow + (float)(tEnd - progressSampleTime)), EstimatedProgress, planEnd);
            t = tEnd;
        }
        while (t < tEnd - 1e-6 && s < planEnd)
        {
            float h = (float)Math.Min(step, tEnd - t);
            float target = (t >= startTime) ? ProgressRate : 0f;
            r += (target - r) * (1f - Mathf.Exp(-h / tau));
            float rEff = Mathf.Min(r, RateLimitAt(s, out int lim));
            if (rEff < r - 1e-4f) LimitingJoint = lim;
            s = Mathf.Min(planEnd, s + Mathf.Max(0f, rEff) * h);
            t += h;
        }

        // ---------------------------
        // 予測姿勢 = 計画(s) + 小さくしていく実機と計画のずれ
        // ---------------------------
        PlanAt(s, tmpA);
        float decay = DeviationGain * (DeviationRecoverTime > 0f
            ? Mathf.Exp(-(float)(tEnd - progressSampleTime) / DeviationRecoverTime)
            : 0f);
        var predicted = new double[NJ];
        for (int j = 0; j < NJ; j++) predicted[j] = tmpA[j] + deviation[j] * decay;

        // 計画をたどり終えて (または実行されないとみなして) 止まっていれば、プレビューを実機に重ねる (切り替えはなめらかに)。
        // 進み具合を終点まで進めてからずれを足すと、終点の少し手前で止まったときに実機と重ならないので、実機の関節角そのものに寄せる
        bool finished = EstimatedProgress >= planEnd - FinishedProgressMargin || RemainingPlanMotionDeg(EstimatedProgress) < FinishedRemainingDeg;
        HoldingDeviation = HoldDeviationWhenFinished
                           && (finished || StartGivenUp)
                           && MaxJointSpeedNow() < MovingJointSpeedDeg;
        float holdTarget = HoldingDeviation ? 1f : 0f;
        holdBlend = HoldBlendTime > 0f
            ? holdBlend + (holdTarget - holdBlend) * (1f - Mathf.Exp(-Time.deltaTime / HoldBlendTime))
            : holdTarget;
        if (holdBlend > 1e-4f)
            for (int j = 0; j < NJ; j++) predicted[j] += JointDelta(j, predicted[j], machineQ[j]) * holdBlend;

        ApplyJointAngles(predicted);
        for (int j = 0; j < NJ; j++) PreviewJoints[j] = predicted[j];
        PreviewPlanTime = s;
        HasPreviewJoints = true;
        return true;
    }

    // 新しい計画を受信した (または物理挙動の予測を使い始めた)
    void OnNewPlan(double now, bool received)
    {
        if (received) FinishSpeedLearning();

        // 似た計画のたどる速さ: 前の計画を覚え、今の計画に似たものを探す。
        // 途中から使い始めたとき (関節角の受信が途切れた後など) は、計画は変わっていないので探し直さない
        if (received) RememberFinishedPlan();
        progressTrack.Clear();
        lastAdvanceProgress = 0f;
        progressReachedTime = -1;
        if (received || currentSignature == null)
        {
            currentSignature = PlanSignature(out currentDuration);
            currentProfile = UseRememberedRateProfile ? FindRememberedProfile(currentSignature, currentDuration) : null;
        }
        UsingRememberedProfile = currentProfile != null;

        planRxTime = received ? now : playbackStartTime;
        progressHistory.Clear();
        EstimatedProgress = 0f;
        progressSampleTime = -1;
        fullSearch = !received;

        // 受信時に関節が動いていれば動作中の計画し直し: 発進遅れを置かず、今のたどる速さから続ける。
        // 途中から使い始めたとき (関節角の受信が途切れた後など) も、動いているかどうかで決める
        float jointSpeed = MaxJointSpeedNow();
        Started = jointSpeed >= MovingJointSpeedDeg;
        if (!Started) MeasuredProgressRate = 0f;
        startArmed = received && !Started;
        Array.Copy(machineQ, rxQ, NJ);

        // 速度上限の学習: この計画が ProgressRate で求める最大角速度
        peakValid = received;
        for (int j = 0; j < NJ; j++) { observedPeakSpeed[j] = 0f; demandedPeakSpeed[j] = 0f; }
        if (received)
        {
            for (int i = 0; i + 1 < PlanPosition.Count; i++)
            {
                double dt = PlanPosition[i + 1].time - PlanPosition[i].time;
                if (dt < 1e-3) continue;
                for (int j = 0; j < NJ; j++)
                {
                    double d = JointDelta(j, PlanPosition[i].joints[j], PlanPosition[i + 1].joints[j]);
                    float v = (float)(Math.Abs(d) / dt * Mathf.Rad2Deg) * ProgressRate;
                    if (v > demandedPeakSpeed[j]) demandedPeakSpeed[j] = v;
                }
            }
        }
    }

    // 実機の関節角に最も近い計画上の時刻を探す
    void UpdateProgress(double sampleTime)
    {
        float planEnd = (float)PlanPosition[PlanPosition.Count - 1].time;
        float dtSample = progressSampleTime >= 0 ? (float)(sampleTime - progressSampleTime) : 0f;
        float sPred = Mathf.Min(planEnd, EstimatedProgress + Mathf.Max(0f, MeasuredProgressRate) * dtSample);
        float lo = Mathf.Max(0f, EstimatedProgress - ProgressSearchBack);
        float hi = Mathf.Min(planEnd, sPred + ProgressSearchAhead);
        if (fullSearch)
        {
            // 計画の途中から使い始めた: 計画全体から探す (前回の推定がないので連続性は考えない)
            lo = 0f; hi = planEnd;
            sPred = Mathf.Clamp((float)(sampleTime - planRxTime) * ProgressRate, 0f, planEnd);
            fullSearch = false;
        }

        const float searchStep = 0.02f;
        float best = EstimatedProgress, bestCost = float.MaxValue;
        for (float s = lo; ; s += searchStep)
        {
            if (s > hi) s = hi;
            PlanAt(s, tmpA);
            double d2 = 0;
            for (int j = 0; j < NJ; j++) { double e = JointDelta(j, tmpA[j], machineQ[j]); d2 += e * e; }
            float prior = ProgressPriorWeight * (s - sPred);
            float cost = (float)d2 + prior * prior;
            if (cost < bestCost) { bestCost = cost; best = s; }
            if (s >= hi) break;
        }

        EstimatedProgress = best;
        progressSampleTime = sampleTime;
        PlanAt(best, tmpA);
        for (int j = 0; j < NJ; j++) deviation[j] = JointDelta(j, tmpA[j], machineQ[j]);

        // たどる速さ = 直近 ProgressRateWindow 秒の s の変化 / 時間
        progressHistory.Add((sampleTime, best));
        if (Started) progressTrack.Add((sampleTime, best));
        if (best > lastAdvanceProgress + ProgressAdvanceStep || progressReachedTime < 0)
        {
            lastAdvanceProgress = best;
            progressReachedTime = sampleTime;
        }
        while (progressHistory.Count > 2 && progressHistory[1].time <= sampleTime - ProgressRateWindow) progressHistory.RemoveAt(0);
        double span = sampleTime - progressHistory[0].time;
        if (span >= 0.2)
            MeasuredProgressRate = Mathf.Clamp((float)((best - progressHistory[0].s) / span), 0f, MaxProgressRate);
    }

    void UpdateLearning(double sampleTime)
    {
        float planEnd = (float)PlanPosition[PlanPosition.Count - 1].time;
        float learnDt = lastLearnTime >= 0 ? Mathf.Clamp((float)(sampleTime - lastLearnTime), 0f, 0.5f) : 0f;
        lastLearnTime = sampleTime;

        // ---------------------------
        // 発進遅れ: 受信時の関節角から StartMoveThresholdDeg 動いた時刻から、
        // モデルでそこまで動くのにかかる時間 (計画上の時刻 / ProgressRate) を引いたもの
        // ---------------------------
        if (!Started && !startArmed && MaxJointSpeedNow() >= MovingJointSpeedDeg)
        {
            Started = true;   // 途中から使い始めた計画で動き出した (発進遅れの学習には使わない)
        }
        if (startArmed)
        {
            double elapsed = sampleTime - planRxTime;
            float moved = 0f;
            for (int j = 0; j < NJ; j++)
                moved = Mathf.Max(moved, Mathf.Abs((float)(JointDelta(j, rxQ[j], machineQ[j]) * Mathf.Rad2Deg)));
            if (moved >= StartMoveThresholdDeg)
            {
                startArmed = false;
                Started = true;
                float s1 = PlanTimeToDeviate(StartMoveThresholdDeg);
                float observed = (float)elapsed - s1 / Mathf.Max(0.05f, ProgressRate);
                // 負の値はモデルが合わなかった回。捨てると中央値が大きい側に偏るので、0 として数える
                if (LearnStartDelay && observed > -1.5f && observed < 5f)
                    StartDelay = AddObservation(observedStartDelays, Mathf.Max(0f, observed));
            }
            else if (elapsed > 10.0)
            {
                startArmed = false;   // 動かなかった: 学習しない
            }
        }

        // ---------------------------
        // 速度上限用: 実測の最大角速度 (0.3 s 間の変化から)
        // ---------------------------
        if (peakValid && jointHistory.Count >= 2)
        {
            var latest = jointHistory[jointHistory.Count - 1];
            for (int i = jointHistory.Count - 2; i >= 0; i--)
            {
                double span = latest.time - jointHistory[i].time;
                if (span < 0.3) continue;
                for (int j = 0; j < NJ; j++)
                {
                    float v = Mathf.Abs((float)(JointDelta(j, jointHistory[i].q[j], latest.q[j]) / span * Mathf.Rad2Deg));
                    if (v > observedPeakSpeed[j]) observedPeakSpeed[j] = v;
                }
                break;
            }
        }

        // ---------------------------
        // たどる速さ: 動いている間で、速度上限に当たっておらず、計画の関節角が変わっている区間の実測から学習
        // ---------------------------
        if (LearnProgressRate && Started && EstimatedProgress < planEnd - 0.2f && MeasuredProgressRate > 0.05f)
        {
            PlanVelocity(EstimatedProgress, tmpB);
            double norm = 0;
            for (int j = 0; j < NJ; j++) norm += tmpB[j] * tmpB[j];
            bool planMoving = Math.Sqrt(norm) > 0.05;   // rad / s (計画の時刻)
            bool limited = RateLimitAt(EstimatedProgress, out _) < 1.2f * MeasuredProgressRate;
            if (planMoving && !limited)
            {
                float k = 1f - Mathf.Exp(-learnDt / Mathf.Max(0.01f, ProgressRateLearnTimeConstant));
                ProgressRate = Mathf.Clamp(ProgressRate + k * (MeasuredProgressRate - ProgressRate), MinProgressRate, MaxProgressRate);
            }
        }
    }

    // 1 つの計画が終わった (次を受信した): その計画の実測の最大角速度が今の上限を超えていれば、上限を引き上げる。
    // 下げる方向には学習しない: 計画が求める速さに実機が届かないのは、多くは油圧の応答の遅れで山がならされるためで、
    // それを速度上限とみなして下げると、速度上限による遅れを過大に見込んでしまう (実測で arm が 35 → 14 deg/s まで下がった)
    void FinishSpeedLearning()
    {
        if (!LearnMaxJointSpeed || !peakValid) return;
        for (int j = 0; j < NJ; j++)
        {
            float obs = observedPeakSpeed[j];
            if (obs < 5f) continue;
            if (obs > MaxJointSpeedDeg[j])
                MaxJointSpeedDeg[j] = Mathf.Max(MaxJointSpeedDeg[j], AddObservation(observedMaxSpeeds[j], obs));
        }
    }

    // 計画上の時刻 s で、どの関節も MaxJointSpeedDeg を超えない、たどる速さの上限
    float RateLimitAt(float s, out int limitingJoint)
    {
        PlanVelocity(s, tmpC);
        float limit = float.MaxValue;
        limitingJoint = -1;
        for (int j = 0; j < NJ; j++)
        {
            double v = Math.Abs(tmpC[j]) * Mathf.Rad2Deg;   // deg / s (計画の時刻)
            if (v < 1e-3 || MaxJointSpeedDeg[j] <= 0f) continue;
            float l = (float)(MaxJointSpeedDeg[j] / v);
            if (l < limit) { limit = l; limitingJoint = j; }
        }
        return limit;
    }

    // 計画上の時刻 s での関節角 (rad, 計画の点の間は線形補間)
    void PlanAt(float s, double[] q)
    {
        var plan = PlanPosition;
        int n = plan.Count;
        if (s <= plan[0].time || n == 1) { for (int j = 0; j < NJ; j++) q[j] = plan[0].joints[j]; return; }
        if (s >= plan[n - 1].time) { for (int j = 0; j < NJ; j++) q[j] = plan[n - 1].joints[j]; return; }
        int lo = 0, hi = n - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (plan[mid].time <= s) lo = mid; else hi = mid;
        }
        double dt = plan[hi].time - plan[lo].time;
        double r = dt > 1e-9 ? (s - plan[lo].time) / dt : 1.0;
        for (int j = 0; j < NJ; j++)
            q[j] = plan[lo].joints[j] + JointDelta(j, plan[lo].joints[j], plan[hi].joints[j]) * r;
    }

    // 計画上の時刻 s での関節の角速度 (rad / s, 計画の時刻あたり)
    void PlanVelocity(float s, double[] v)
    {
        const float h = 0.05f;
        PlanAt(s - h, tmpA);
        PlanAt(s + h, v);
        for (int j = 0; j < NJ; j++) v[j] = JointDelta(j, tmpA[j], v[j]) / (2 * h);
    }

    // ===========================================================================
    // 似た計画のたどる速さ
    // ===========================================================================
    class RateProfile
    {
        public float Duration;     // 計画の長さ (s)
        public double[] Signature; // 計画を 8 等分した 9 点の関節角 (rad, 9 × 4)
        public float[] Progress;   // 動き出してから 0, 0.1, 0.2, ... s 後の進み具合 (計画上の時刻, 前に戻らない)

        // 進み具合 s に初めて着いた時刻 (動き出してからの s)
        public float TimeToReach(float s)
        {
            for (int i = 0; i < Progress.Length; i++) if (Progress[i] >= s) return i * ProfileStep;
            return (Progress.Length - 1) * ProfileStep;
        }
        // 進み具合 s を超えて先に進んだ時刻 (それまでは s の手前で止まっていた)
        public float TimeToLeave(float s)
        {
            for (int i = 0; i < Progress.Length; i++) if (Progress[i] >= s) return Mathf.Max(0, i - 1) * ProfileStep;
            return (Progress.Length - 1) * ProfileStep;
        }
        // 動き出してから time 秒後の進み具合
        public float ProgressAt(float time)
        {
            float x = Mathf.Clamp(time / ProfileStep, 0f, Progress.Length - 1);
            int i = Mathf.Min((int)x, Progress.Length - 2);
            if (i < 0) return Progress[0];
            return Mathf.Lerp(Progress[i], Progress[i + 1], x - i);
        }
    }
    const int SignaturePoints = 9;
    const float ProfileStep = 0.1f;
    const float ProgressAdvanceStep = 0.02f;   // 進み具合がこれ以上増えたら「進んだ」とみなす (計画上の時刻 s)
    readonly List<RateProfile> rateProfiles = new List<RateProfile>();
    RateProfile currentProfile;
    double[] currentSignature;
    float currentDuration;
    readonly List<(double time, float s)> progressTrack = new List<(double, float)>();   // 今の計画で動き出してからの進み具合
    float lastAdvanceProgress;        // 最後に進んだときの進み具合
    double progressReachedTime = -1;  // その進み具合に着いた時刻

    // 今の計画の特徴 (8 等分した 9 点の関節角)
    double[] PlanSignature(out float duration)
    {
        duration = (float)PlanPosition[PlanPosition.Count - 1].time;
        var sig = new double[SignaturePoints * NJ];
        for (int k = 0; k < SignaturePoints; k++)
        {
            PlanAt(duration * k / (SignaturePoints - 1), tmpB);
            for (int j = 0; j < NJ; j++) sig[k * NJ + j] = tmpB[j];
        }
        return sig;
    }

    // 覚えた計画のうち、今の計画に最も似たもの (なければ null)
    RateProfile FindRememberedProfile(double[] sig, float duration)
    {
        RateProfile best = null;
        double bestErr = double.MaxValue;
        foreach (var p in rateProfiles)
        {
            if (Mathf.Abs(p.Duration - duration) > PlanMatchDurationRatio * duration) continue;
            double err = 0;
            for (int i = 0; i < sig.Length; i++)
                err = Math.Max(err, Math.Abs(JointDelta(i % NJ, p.Signature[i], sig[i])));
            err *= Mathf.Rad2Deg;
            if (err < PlanMatchToleranceDeg && err < bestErr) { bestErr = err; best = p; }
        }
        return best;
    }

    // 実行し終えた計画の「動き出してから計画の各位置に何秒で着いたか」を覚える
    void RememberFinishedPlan()
    {
        if (currentSignature == null || progressTrack.Count < 20 || currentDuration < 0.5f) return;
        double t0 = progressTrack[0].time, t1 = progressTrack[progressTrack.Count - 1].time;
        if (t1 - t0 < 2.0) return;

        // 0.1 s ごとの進み具合 (前に戻らないよう、それまでの最大値をとる)
        int n = (int)((t1 - t0) / ProfileStep) + 1;
        var sv = new float[n];
        int k = 0;
        float sMax = 0f;
        for (int i = 0; i < n; i++)
        {
            double t = t0 + i * ProfileStep;
            while (k < progressTrack.Count - 2 && progressTrack[k + 1].time < t) k++;
            var a = progressTrack[k];
            var b = progressTrack[Math.Min(k + 1, progressTrack.Count - 1)];
            double span = b.time - a.time;
            float v = span > 1e-6 ? Mathf.Lerp(a.s, b.s, (float)((t - a.time) / span)) : b.s;
            sMax = Mathf.Max(sMax, v);
            sv[i] = sMax;
        }
        if (sMax < RememberMinCoverage * currentDuration) return;   // 途中までしか実行していない

        rateProfiles.Add(new RateProfile { Duration = currentDuration, Signature = currentSignature, Progress = sv });
        while (rateProfiles.Count > Mathf.Max(1, MaxRememberedPlans)) rateProfiles.RemoveAt(0);
        RememberedPlanCount = rateProfiles.Count;
    }

    // 計画上の時刻 s から終点までに、各関節が動く角度の最大値 (deg)
    float RemainingPlanMotionDeg(float s)
    {
        PlanAt(s, tmpB);
        var end = PlanPosition[PlanPosition.Count - 1].joints;
        double m = 0;
        for (int j = 0; j < NJ; j++)
        {
            double qs = tmpB[j];
            m = Math.Max(m, Math.Abs(JointDelta(j, qs, end[j])));
            // 途中で行って戻る動きも数える
            for (int i = 0; i < PlanPosition.Count; i++)
                if (PlanPosition[i].time > s) m = Math.Max(m, Math.Abs(JointDelta(j, qs, PlanPosition[i].joints[j])));
        }
        return (float)(m * Mathf.Rad2Deg);
    }

    // 計画の始点から、いずれかの関節が thresholdDeg 変わる計画上の時刻
    float PlanTimeToDeviate(float thresholdDeg)
    {
        var p0 = PlanPosition[0].joints;
        for (int i = 1; i < PlanPosition.Count; i++)
            for (int j = 0; j < NJ; j++)
                if (Math.Abs(JointDelta(j, p0[j], PlanPosition[i].joints[j])) * Mathf.Rad2Deg >= thresholdDeg)
                    return (float)PlanPosition[i].time;
        return 0f;
    }

    // 直近 1 s の関節角の変化から求めた、各関節の角速度の最大値 (deg/s)
    float MaxJointSpeedNow()
    {
        if (jointHistory.Count < 2) return 0f;
        var a = jointHistory[0];
        var b = jointHistory[jointHistory.Count - 1];
        double span = b.time - a.time;
        if (span < 0.1) return 0f;
        float m = 0f;
        for (int j = 0; j < NJ; j++)
            m = Mathf.Max(m, Mathf.Abs((float)(JointDelta(j, a.q[j], b.q[j]) / span * Mathf.Rad2Deg)));
        return m;
    }

    // b − a (rad)。swing (0) は ±π に折り返す
    static double JointDelta(int j, double a, double b)
    {
        double d = b - a;
        if (j == 0)
        {
            d = Math.IEEERemainder(d, 2 * Math.PI);
        }
        return d;
    }

    static float AddObservation(List<float> history, float value)
    {
        history.Add(value);
        if (history.Count > LearnHistorySize) history.RemoveAt(0);
        var sorted = new List<float>(history);
        sorted.Sort();
        int n = sorted.Count;
        return (n % 2 == 1) ? sorted[n / 2] : 0.5f * (sorted[n / 2 - 1] + sorted[n / 2]);
    }
}
