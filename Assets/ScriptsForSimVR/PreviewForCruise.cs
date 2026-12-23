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

    [Header("予測の改良 (false で従来方式)")]
    [Tooltip("速度推定・経路上の補間・横ずれ補正を使う。false で従来の予測方式")]
    public bool UseImprovedPrediction = true;
    [Tooltip("速度推定の窓 (s)。実機姿勢の受信ごとに走行距離を積算し、この時間で割る")]
    public float SpeedWindow = 1.0f;
    [Tooltip("この時間 (s) 姿勢が更新されなければ停止とみなす")]
    public float SpeedStaleTime = 1.5f;
    [Tooltip("速度推定の時刻に姿勢メッセージの header.stamp を使う (false または stamp が無いときは受信時刻)")]
    public bool UsePoseStamp = true;
    [Tooltip("速度推定に header.stamp を使っているか (確認用)")]
    public bool UsingPoseStamp = false;
    [Tooltip("実機の姿勢が届くまでの間も推定速度でプレビューを進め、階段状の動きをなくす")]
    public bool SmoothBetweenPoseUpdates = true;
    [Tooltip("姿勢が届かないとき、推定速度で先に進める時間の上限 (s)")]
    public float MaxExtrapolationTime = 0.5f;
    [Tooltip("予測距離 (推定速度 × PredictTime) をならす時定数 (s)。姿勢が届くたびの予測距離の段差をなくす。0 でならさない")]
    public float DistanceSmoothTime = 0.1f;
    [Tooltip("実機の経路からの横ずれを予測位置に引き継ぐ割合 (0 で補正なし)")]
    [Range(0f, 1f)] public float LateralOffsetGain = 0.5f;
    [Tooltip("横ずれ補正の最大量 (m)")]
    public float MaxLateralOffset = 1.0f;
    [Tooltip("実機が停止したらプレビューを実機の位置に合わせる。発進予測中は経路に沿って進めつつ、横方向の位置だけ実機に合わせる")]
    public bool SnapToMachineWhenStopped = true;
    [Tooltip("動き出した後、横ずれ補正を目標値 (LateralOffsetGain 倍) まで移す時定数 (s)。0 で即時")]
    public float LateralOffsetRecoverTime = 1.0f;

    [Header("発進予測 (経路受信 = 発進とみなす)")]
    [Tooltip("停止中に新しい経路を受信したら、実機が発進するとみなして予測する")]
    public bool PredictStartOnPathReceive = true;
    [Tooltip("経路受信から実機が動き出すまでの遅れ (s)。LearnStartDelay が true なら実測から更新される")]
    public float StartDelay = 0.8f;
    [Tooltip("経路受信から実機が動き出すまでの遅れを、毎回の発進から学習する")]
    public bool LearnStartDelay = true;
    [Tooltip("経路受信時の速度が CruiseSpeed のこの割合未満なら発進予測を始める（停止直前の減速中に受信した場合も含めるため）")]
    [Range(0f, 1f)] public float StartTriggerSpeedRatio = 0.6f;
    [Tooltip("発進後の巡航速度 (m/s)。LearnCruiseSpeed が true なら走行中の速度から更新される")]
    public float CruiseSpeed = 0.8f;
    [Tooltip("走行中の速度から巡航速度を学習する")]
    public bool LearnCruiseSpeed = true;
    [Tooltip("巡航速度の学習の時定数 (s)")]
    public float CruiseLearnTimeConstant = 10f;
    [Tooltip("学習に使う速度の上限 (m/s)。姿勢の飛びによる外れ値対策")]
    public float MaxCruiseSpeed = 2.0f;
    [Tooltip("発進時の加速の時定数 (s)。LearnAccelTimeConstant が true なら実測から更新される")]
    public float AccelTimeConstant = 1.0f;
    [Tooltip("発進時の加速の時定数を、毎回の発進から学習する")]
    public bool LearnAccelTimeConstant = true;
    [Tooltip("学習する時定数の下限・上限 (s)")]
    public float MinAccelTimeConstant = 0.2f;
    public float MaxAccelTimeConstant = 4.0f;
    [Tooltip("発進後に到達する速度 (m/s)。走行中の巡航速度より遅いことが多いので別に持つ。LearnStartCruiseSpeed が true なら実測から更新される")]
    public float StartCruiseSpeed = 0.8f;
    [Tooltip("発進後の到達速度を、毎回の発進から学習する")]
    public bool LearnStartCruiseSpeed = true;
    [Tooltip("この速度 (m/s) 未満なら停止中とみなす")]
    public float StoppedSpeed = 0.1f;
    [Tooltip("発進前の旋回で、StartDelay にこの時間 (s) + 2 s を足しても旋回が始まらなければ、旋回の仮定をやめる")]
    public float StartCancelTime = 1.5f;
    [Tooltip("予測した発進時刻からこの時間 (s) が過ぎても動かなければ、発進予測を取り消す")]
    public float StartGiveUpTime = 2.5f;
    [Tooltip("経路を受信したとき実機が StoppedSpeed 以上で動いていれば、停止からの発進ではなく走行中の計画し直しとみなす。" +
             "発進遅れを置かずに今の速度から StartCruiseSpeed まで加速すると予測し、発進遅れの学習にも使わない")]
    public bool TreatMovingReceiveAsReplan = true;
    [Tooltip("発進の加速モデルを、受信後に実機が実際に進んだ距離に合わせる。予定より発進が遅れたとき、予測が先に行きすぎないようにする")]
    public bool AlignStartToProgress = true;
    [Tooltip("確認用: 走行中の計画し直しとして予測しているか")]
    public bool ReplanWhileMoving;
    [Tooltip("確認用: 発進予測中か")]
    public bool StartPredicting;

    [Header("発進前のその場旋回 (Nav2 Rotation Shim Controller)")]
    [Tooltip("経路の向きと機械の向きが大きく違うとき、その場で旋回してから発進すると予測する")]
    public bool PredictRotateBeforeStart = true;
    [Tooltip("Rotation Shim の angular_dist_threshold (deg)。経路の向きとの差がこれより大きいと旋回し、これ以下になったら発進する")]
    public float ShimAngularDistThresholdDeg = 45f;
    [Tooltip("Rotation Shim の forward_sampling_distance (m)。経路の始点からこの距離以上離れた最初の点の方向を経路の向きとする")]
    public float ShimForwardSamplingDistance = 0.5f;
    [Tooltip("後退で経路をたどれる場合 true。向きの差が 90° を超えるときは後ろ向きとの差で判定する" +
             "（実機のログでは、真後ろに向かう経路は旋回せずに後退で発進していた）")]
    public bool ShimAllowReverse = true;
    [Tooltip("その場旋回の角速度 (deg/s)。LearnRotateSpeed が true なら実測から更新される")]
    public float RotateSpeed = 20f;
    [Tooltip("その場旋回の角速度を、毎回の旋回から学習する")]
    public bool LearnRotateSpeed = true;
    [Tooltip("確認用: 経路の向きと機械の向きの差 (deg)")]
    public float StartHeadingError;
    [Tooltip("確認用: 発進前の旋回を待っているか")]
    public bool RotatingBeforeStart;

    [Header("速度指令 (cmd_vel) による予測")]
    [Tooltip("SubscriberObject に CmdVelSubscriber があり、速度指令を受信できている間は指令から予測する。" +
             "受信できないとき (指令が CmdVelTimeout 以上途切れたとき) は、位置だけによる予測に戻る")]
    public bool UseCmdVel = true;
    [Tooltip("この時間 (s) 速度指令が届かなければ、受信できていないとみなす")]
    public float CmdVelTimeout = 0.5f;
    [Tooltip("指令がこの値 (m/s または rad/s) を超えたら、コントローラが動かし始めたとみなす")]
    public float CmdActiveThreshold = 0.01f;
    [Tooltip("指令から実機が反応し始めるまでのむだ時間 (s)。LearnCmdVelResponse が true なら実測から更新される")]
    public float CmdDeadTime = 0.3f;
    [Tooltip("指令に対する実機の速度の応答の時定数 (s)。LearnCmdVelResponse が true なら実測から更新される")]
    public float CmdTimeConstant = 0.5f;
    [Tooltip("むだ時間と時定数を、指令と推定速度の記録から学習する")]
    public bool LearnCmdVelResponse = true;
    [Tooltip("指令が加速・減速の途中 (velocity smoother 等で徐々に変わっている) なら、その変化がこの先も続くと仮定する。" +
             "false なら最新の指令がそのまま続くと仮定する")]
    public bool ExtrapolateCmdRamp = true;
    [Tooltip("指令の変化率を求める時間 (s)")]
    public float CmdSlopeWindow = 1.0f;
    [Tooltip("発進時に指令が 0 から上がる速さ (m/s²)。指令が上がっている途中は、直近の変化率とこの値の大きい方で延長する" +
             "（出始めの直後は直近の変化率に指令 0 の時間が含まれ、小さく出るため）。LearnCmdStartRamp が true なら実測から更新される")]
    public float CmdStartRamp = 0.4f;
    [Tooltip("発進時に指令が上がる速さを、毎回の発進から学習する")]
    public bool LearnCmdStartRamp = true;
    [Tooltip("確認用: 速度指令で予測しているか")]
    public bool UsingCmdVel;
    [Tooltip("確認用: 最後に受信した前後方向の速度指令 (m/s, 後退は負)")]
    public float CmdLinear;

    [Header("外れ値対策")]
    [Tooltip("姿勢の1回の更新でこの距離 (m) を超える移動は位置の飛びとみなし、速度推定をリセットする。" +
             "姿勢メッセージはまとめて届くことがあり更新間隔が当てにならないので、速さではなく距離で判定する")]
    public float MaxPoseJump = 2.0f;
    [Tooltip("経路を一度も受信していない間はプレビューを動かさない（シーンに保存された古い経路を使わない）")]
    public bool RequirePathReceived = true;

    [Tooltip("確認用: 推定速度 (m/s)")]
    public float EstimatedSpeed;
    [Tooltip("確認用: 実機の経路からの横ずれ (m, + が経路の右)")]
    public float MachineCrossTrack;
    [Tooltip("確認用: 予測位置に加えている横ずれ補正 (m)")]
    public float AppliedLateralOffset;

    [Header("回転設定")]
    [Tooltip("モデルの前方向が+Zでない場合の補正角 (deg)")]
    public float RotationOffsetY = 0f;
    [Tooltip("接線を求める際に前後へ進む距離 (m)")]
    public float TangentLookDistance = 1.0f;
    [Tooltip("回転の追従速度 (0で即時)")]
    public float RotationSmoothing = 8f;
    [Tooltip("この速度 (m/s) 未満では停止中とみなし、向きを更新しない")]
    public float RotationHoldSpeed = 0.2f;
    [Tooltip("回転の最大角速度 (deg/s)。0以下で無制限")]
    public float MaxRotationSpeedDeg = 30f;
    [Tooltip("目標の向きとの差がこの角度 (deg) 未満なら回転しない")]
    public float RotationDeadbandDeg = 3f;
    [Tooltip("停止中は実機の車体の向き（ヨー角）に追従する。その場旋回を反映するため")]
    public bool FollowMachineHeadingWhenStopped = true;
    public List<(DateTime time, Vector3 position)> PlanPositon;///for evaluate///

    [Header("地形の傾斜に合わせる (roll / pitch)")]
    [Tooltip("モデル周辺の terrain の傾斜に合わせて roll / pitch を付ける")]
    public bool AlignToTerrain = true;
    [Tooltip("前後方向のサンプル距離 (m)。車体長の半分程度")]
    public float TerrainSampleHalfLength = 3.0f;
    [Tooltip("左右方向のサンプル距離 (m)。車体幅の半分程度")]
    public float TerrainSampleHalfWidth = 1.5f;
    [Tooltip("傾きの最大角 (deg)。地形の段差などで極端に傾かないようにする")]
    public float MaxTiltDeg = 30f;
    [Tooltip("傾きの追従速度 (0で即時)")]
    public float TiltSmoothing = 8f;

    [Header("関節設定")]
    [Tooltip("DumpVesselSubscriber の AngleOfSwing / AngleOfVessel をプレビューモデルに反映する")]
    public bool CopyJointFromMachine = true;

    [Header("後退走行の判定")]
    [Tooltip("実機が車体の後ろ向きに走っているときは、プレビューも経路接線の逆を向ける")]
    public bool FollowMachineTravelDirection = true;
    [Tooltip("この速度 (m/s) 以下では前進/後退の判定を更新しない")]
    public float DirectionDetectMinSpeed = 0.2f;
    [Tooltip("前進/後退の判定が切り替わるまでに、同じ判定が続く必要がある時間 (s)")]
    public float ReverseSwitchHoldTime = 1.0f;
    [Tooltip("移動方向と車体前方向のなす角の cos がこの値を超えたときだけ判定する（横滑り・ノイズ対策）")]
    [Range(0f, 1f)] public float DirectionDotThreshold = 0.5f;
    [Tooltip("現在、実機が車体の後ろ向きに走っていると判定されているか")]
    public bool IsReversing;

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
    CmdVelSubscriber CmdVelSub;
    ModeSelector mode;

    // 関節反映用 (実機の角度取得元 / プレビュー側の関節)
    DumpVesselSubscriber MachineVessel;
    Transform previewSwing, previewVessel;
    Quaternion previewSwingInitialLocal = Quaternion.identity;
    Quaternion previewVesselInitialLocal = Quaternion.identity;
    float reverseCandidateTime = 0f;
    bool rotationInitialized = false;
    // 傾きを含まない向き（ヨーのみ）と、地形による傾き。transform.rotation = currentTilt * currentYaw
    Quaternion currentYaw = Quaternion.identity;
    Quaternion currentTilt = Quaternion.identity;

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

    // 改良版の速度推定用: 姿勢更新ごとの (時刻, 積算走行距離)
    // time は header.stamp (秒) または受信時刻 (Time.time)
    readonly List<(double time, float arc)> poseTrack = new List<(double, float)>();
    Vector3 lastPose;
    bool hasLastPose = false;
    float arcLength = 0f;
    float startArcBase = 0f;   // 発進予測の基準にする走行距離 (受信時、または旋回の終わり)
    float startAlongBase = float.NaN;   // 発進予測の基準にする、経路に沿った実機の位置 (m)
    float smoothedDistance = 0f;     // ならした予測距離 (SmoothBetweenPoseUpdates 用)
    int lastPoseReceiveCount = -1;   // 最後に取り込んだ PoseSubscriber.PoseReceiveCount
    float lastSampleUnityTime = -1f; // 最後に姿勢を取り込んだ Time.time (停止判定用)

    // 発進予測用
    int lastPathReceiveCount = -1;
    float predictedStartTime;

    // 発進遅れの学習用
    bool delayLearning = false;   // 今回の受信について学習中か
    bool stopSeen = false;        // 受信後に停止したか
    float learnRxTime;
    Vector3 stopPos;

    // 発進前の旋回用
    float rotStartTime = -1f;     // 旋回が始まったと判定した時刻 (-1: まだ)
    Vector3 rotStartFwd;          // そのときの機械の前方向
    Vector3 rotRxPos;             // 経路受信時の位置
    Vector3 rotRxFwd;             // 経路受信時の機械の前方向
    Vector3 rotPathDir;           // 経路受信時に求めた経路の向き (機械の位置から経路上の点への方向)。
                                  // その場旋回中は位置がほぼ変わらないので固定し、後退などで点を通り過ぎても向きが反転しないようにする
    float learnRotDuration = 0f;  // 今回の旋回にかかった時間 (s)。発進遅れの学習で差し引く
    readonly List<float> observedRotateSpeeds = new List<float>();
    const float RotateDetectAngle = 3f;  // 向きの差がこれだけ減ったら旋回開始とみなす (deg)

    void Start()
    {
        SelectorObject = GameObject.Find("FieldManager");
        Reference = GameObject.Find("MapReferencePoint");
        targetObject = this.gameObject;
        mode = SelectorObject.GetComponent<ModeSelector>();

        ModelIdentifier = SubscriberObject.GetComponent<ModelIdentifier>();
        MachinePoseSubscriber = SubscriberObject.GetComponent<PoseSubscriber>();
        PathSub = SubscriberObject.GetComponent<PathSubscriber>();
        CmdVelSub = SubscriberObject.GetComponent<CmdVelSubscriber>();
        // プレビュー生成前に受信済みの経路は発進予測の対象にしない
        lastPathReceiveCount = PathSub != null ? PathSub.ReceiveCount : 0;

        FieldManager = SelectorObject.GetComponent<FieldMainManager>();
        PlanPositon = new List<(DateTime, Vector3)>();///for evaluate///

        // 生成時の向きからヨーだけを初期値にする
        Vector3 f0 = transform.forward; f0.y = 0f;
        if (f0.sqrMagnitude > 1e-6f) currentYaw = Quaternion.LookRotation(f0.normalized, Vector3.up);

        // 実機の DumpVesselSubscriber が動かしている関節と同名の関節をプレビュー側から探す
        MachineVessel = SubscriberObject.GetComponent<DumpVesselSubscriber>();
        if (MachineVessel != null)
        {
            if (MachineVessel.SwingObject != null)
                previewSwing = FindChildRecursive(transform, MachineVessel.SwingObject.name);
            if (MachineVessel.VesselObject != null)
                previewVessel = FindChildRecursive(transform, MachineVessel.VesselObject.name);
            if (previewSwing != null) previewSwingInitialLocal = previewSwing.localRotation;
            if (previewVessel != null) previewVesselInitialLocal = previewVessel.localRotation;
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
        Quaternion vesselRot = Quaternion.Euler(vesselAngle, 0f, 0f);

        // DumpVesselSubscriber と同じく、親リンクに対するローカル回転で適用する
        if (MachineVessel.JointSelection == DumpVesselSubscriber.JointOption.SwingAndVessel)
        {
            Quaternion swingRot = Quaternion.Euler(0f, swing, 0f);
            if (previewSwing != null)
                previewSwing.localRotation = previewSwingInitialLocal * swingRot;
            if (previewVessel != null)
            {
                bool vesselUnderSwing = previewSwing != null && previewVessel.IsChildOf(previewSwing);
                previewVessel.localRotation = vesselUnderSwing
                    ? previewVesselInitialLocal * vesselRot
                    : previewVesselInitialLocal * swingRot * vesselRot;
            }
        }
        else if (MachineVessel.JointSelection == DumpVesselSubscriber.JointOption.VesselOnly)
        {
            if (previewVessel != null)
                previewVessel.localRotation = previewVesselInitialLocal * vesselRot;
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
        if (UseImprovedPrediction && RequirePathReceived && PathSub.ReceiveCount == 0) return;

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
        float speed = UseImprovedPrediction ? CalcEventSpeed(currentPos) : CalcSmoothedSpeed();
        EstimatedSpeed = speed;
        float predictedDistance = speed * PredictTime;
        if (UseImprovedPrediction)
        {
            predictedDistance = ApplyStartPrediction(speed, predictedDistance, currentPos);
            // 速度指令を受信できていれば、指令から予測する (できなければ位置だけによる予測のまま)
            if (UpdateCmdVel(speed)) predictedDistance = CmdVelDistance(Time.time);
            if (SmoothBetweenPoseUpdates)
            {
                // 予測距離は姿勢が届くたびに段差がつくので、短い時定数でならす
                smoothedDistance = (DistanceSmoothTime > 0f)
                    ? Mathf.Lerp(smoothedDistance, predictedDistance, 1f - Mathf.Exp(-Time.deltaTime / DistanceSmoothTime))
                    : predictedDistance;
                // 実機の位置は次の姿勢が届くまで止まったままなので、最後に届いてからの経過時間分を推定速度で先に進める。
                // 次の姿勢が届くと基準位置が同じだけ進み、この分は 0 に戻るので、プレビューは連続的に動く
                float sincePose = (MachinePoseSubscriber.LastPoseReceivedTime >= 0f)
                    ? Mathf.Clamp(Time.time - MachinePoseSubscriber.LastPoseReceivedTime, 0f, MaxExtrapolationTime)
                    : 0f;
                predictedDistance = smoothedDistance + speed * sincePose;
            }
            else
            {
                smoothedDistance = predictedDistance;
            }
        }
        if (FollowMachineTravelDirection) UpdateReversing(speed);

        int previewIndex;
        Vector3 previewPos;
        if (UseImprovedPrediction)
        {
            // ---------------------------
            // 経路の線分に実機を射影し、そこから経路に沿って連続的に進めた点を予測位置にする
            // （経路点への吸着による階段状の動きをなくす）
            // ---------------------------
            List<Vector3> path = PathSub.PathPoints;
            Vector3 localPos = currentPos - Reference.transform.position;
            ProjectOnPath(localPos, path, out int seg, out float segT, out Vector3 proj, out float behindStart);
            Vector3 local;
            int previewSeg; float previewT;
            if (behindStart > 0f)
            {
                // 実機が経路の始点より手前にいる: 手前の距離を差し引いて進める (始点の手前は最初の線分を延長して扱う)
                Vector3 dir0 = path[1] - path[0]; dir0.y = 0f; dir0 = dir0.sqrMagnitude > 1e-8f ? dir0.normalized : Vector3.zero;
                proj = path[0] - dir0 * behindStart;
                float adv = predictedDistance - behindStart;
                if (adv >= 0f) local = AdvanceAlongPath(path, 0, 0f, adv, out previewSeg, out previewT);
                else { local = path[0] + dir0 * adv; previewSeg = 0; previewT = 0f; }
            }
            else
            {
                local = AdvanceAlongPath(path, seg, segT, predictedDistance, out previewSeg, out previewT);
            }
            previewIndex = previewT < 0.5f ? previewSeg : previewSeg + 1;

            // 実機の経路からの横ずれを、予測位置にも一部引き継ぐ
            Vector3 rightHere = SegmentRight(path, seg);
            Vector3 d = localPos - proj; d.y = 0f;
            MachineCrossTrack = Vector3.Dot(d, rightHere);
            float lateralTarget = Mathf.Clamp(LateralOffsetGain * MachineCrossTrack, -MaxLateralOffset, MaxLateralOffset);
            if (SnapToMachineWhenStopped && speed < StoppedSpeed)
            {
                // 停止中: 横方向は実機のずれをそのまま使う (上限なし)
                AppliedLateralOffset = MachineCrossTrack;
                if (StartPredicting)
                    local += SegmentRight(path, previewSeg) * AppliedLateralOffset; // 発進予測中は経路に沿って先に進める
                else
                    local = new Vector3(localPos.x, local.y, localPos.z);           // それ以外は実機の位置に重ねる (高さは後で terrain から求める)
            }
            else
            {
                // 走行中: プレビューが横に飛ばないよう、目標値までなめらかに移す
                AppliedLateralOffset = (LateralOffsetRecoverTime > 0f)
                    ? Mathf.Lerp(AppliedLateralOffset, lateralTarget, 1f - Mathf.Exp(-Time.deltaTime / LateralOffsetRecoverTime))
                    : lateralTarget;
                local += SegmentRight(path, previewSeg) * AppliedLateralOffset;
            }

            previewPos = local + Reference.transform.position;
        }
        else
        {
            // ---------------------------
            // 経路上で現在位置に最も近い点を探す
            // ---------------------------
            int closestIndex = GetClosestPointIndex(currentPos - Reference.transform.position, PathSub.PathPoints);

            // ---------------------------
            // t秒後の未来位置（経路上）インデックスを計算
            // ---------------------------
            previewIndex = GetPreviewIndex(closestIndex, PathSub.PathPoints, predictedDistance);

            // ---------------------------
            // Unity座標系に変換
            // ---------------------------
            previewPos = PathSub.PathPoints[previewIndex] + Reference.transform.position;
        }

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
        // 走行中   : 経路の接線方向を向く
        // 停止中   : 経路の接線は waypoint 付近で不安定なので使わず、
        //            実機の車体ヨー角に追従する（その場旋回もこれで反映される）
        bool moving = speed >= RotationHoldSpeed;
        bool hasTarget = false;
        Quaternion targetRot = currentYaw;

        if (moving || !rotationInitialized)
        {
            if (tangent.sqrMagnitude > 1e-6f)
            {
                // 実機が車体後ろ向きに走っている（例: 上部を180°旋回させて走行）場合は、
                // 車体（下部）を経路の逆向きに向ける。上部は CopyJoints で swing 角が掛かる。
                if (FollowMachineTravelDirection && IsReversing) tangent = -tangent;
                targetRot = Quaternion.LookRotation(tangent, Vector3.up)
                          * Quaternion.Euler(0f, RotationOffsetY, 0f);
                hasTarget = true;
            }
        }
        else if (FollowMachineHeadingWhenStopped && TryGetMachineYaw(out Quaternion machineYaw))
        {
            targetRot = machineYaw;
            hasTarget = true;
        }

        if (hasTarget)
        {
            Quaternion current = currentYaw;
            if (!rotationInitialized)
            {
                currentYaw = targetRot;
                rotationInitialized = true;
            }
            else if (Quaternion.Angle(current, targetRot) >= RotationDeadbandDeg)
            {
                Quaternion next = (RotationSmoothing > 0f)
                    ? Quaternion.Slerp(current, targetRot,
                                       1f - Mathf.Exp(-RotationSmoothing * Time.deltaTime))
                    : targetRot;
                // 角速度の上限をかける
                if (MaxRotationSpeedDeg > 0f)
                    next = Quaternion.RotateTowards(current, next, MaxRotationSpeedDeg * Time.deltaTime);
                currentYaw = next;
            }
        }

        // ---------------------------
        // 地形の傾斜に合わせて roll / pitch を付ける
        // ---------------------------
        Quaternion targetTilt = AlignToTerrain ? CalcTerrainTilt(previewPos, currentYaw) : Quaternion.identity;
        currentTilt = (TiltSmoothing > 0f)
            ? Quaternion.Slerp(currentTilt, targetTilt, 1f - Mathf.Exp(-TiltSmoothing * Time.deltaTime))
            : targetTilt;
        targetObject.transform.rotation = currentTilt * currentYaw;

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
    // 改良版の速度推定
    // 実機の姿勢が更新されたときだけ走行距離 (水平) を積算し、直近 SpeedWindow 秒の距離 / 時間 を速度とする。
    // 時刻には姿勢メッセージの header.stamp を使い、通信遅れのばらつきが速度の揺れにならないようにする。
    // stamp が入っていない (0) ときや UsePoseStamp = false のときは受信時刻 (Time.time) を使う。
    // ---------------------------
    float CalcEventSpeed(Vector3 currentPos)
    {
        float now = Time.time;
        double stamp = MachinePoseSubscriber.LastPoseStamp;
        bool useStamp = UsePoseStamp && stamp > 0;
        if (useStamp != UsingPoseStamp)
        {
            // 時刻の基準が変わったら、異なる時計の値が混ざらないように推定をやり直す
            poseTrack.Clear();
            UsingPoseStamp = useStamp;
        }

        // 新しい姿勢の取り込み
        //   stamp を使うとき: メッセージを受信するたび (停止中の同じ位置も 0 m 移動として取り込む)
        //   受信時刻を使うとき: 位置が変わったとき (従来どおり)
        bool newSample = useStamp
            ? MachinePoseSubscriber.PoseReceiveCount != lastPoseReceiveCount
            : (!hasLastPose || (currentPos - lastPose).sqrMagnitude > 1e-10f);
        if (newSample)
        {
            double t = useStamp ? stamp : now;
            if (poseTrack.Count > 0 && t <= poseTrack[poseTrack.Count - 1].time)
            {
                // stamp が進んでいない / 戻った (同じ stamp の再送、時計のリセット等)
                if (t < poseTrack[poseTrack.Count - 1].time - 0.5) poseTrack.Clear();
                else newSample = false;
            }
        }
        if (newSample)
        {
            double t = useStamp ? stamp : now;
            if (hasLastPose && poseTrack.Count > 0)
            {
                float step = HorizontalDistance(currentPos, lastPose);
                if (step > MaxPoseJump)
                {
                    // 位置の飛び（自己位置推定の外れ等）: 距離に加えず、速度推定をやり直す
                    poseTrack.Clear();
                    step = 0f;
                }
                arcLength += step;
            }
            lastPose = currentPos;
            hasLastPose = true;
            lastSampleUnityTime = now;
            poseTrack.Add((t, arcLength));
        }
        lastPoseReceiveCount = MachinePoseSubscriber.PoseReceiveCount;

        if (poseTrack.Count == 0) return 0f;
        var latest = poseTrack[poseTrack.Count - 1];
        while (poseTrack.Count > 2 && poseTrack[1].time <= latest.time - SpeedWindow) poseTrack.RemoveAt(0);

        // しばらく姿勢が更新されていなければ停止 (受信側の時刻で判定)
        if (now - lastSampleUnityTime > SpeedStaleTime) return 0f;

        var first = poseTrack[0];
        double dt = latest.time - first.time;
        if (dt < 0.05) return 0f;
        return (float)((latest.arc - first.arc) / dt);
    }

    // ---------------------------
    // 速度指令 (cmd_vel) による予測
    // 実機の速度は、指令にむだ時間 CmdDeadTime だけ遅れて、時定数 CmdTimeConstant の一次遅れで追従するとみなす。
    // むだ時間の間に実機が従うのは既に受信した過去の指令なので、指令の履歴をそのまま使い、その先は最新の指令が続くと仮定する。
    // 経路を受信してから、コントローラが最初の指令 (前進・旋回) を出すまでは、位置だけによる発進予測を使う。
    // ---------------------------
    readonly List<(float time, float cmd)> cmdHistory = new List<(float, float)>();
    readonly List<(float cmd, float speed)> cmdFitBuffer = new List<(float, float)>();   // CmdFitInterval ごとの (指令, 推定速度)
    readonly List<float> observedCmdDeadTimes = new List<float>();
    readonly List<float> observedCmdTaus = new List<float>();
    const float CmdFitInterval = 0.1f;   // 学習用の記録の間隔 (s)
    const float CmdFitBufferTime = 30f;  // 学習に使う記録の長さ (s)
    const float CmdFitPeriod = 5f;       // 学習の間隔 (s)
    int lastCmdReceiveCount = 0;
    float lastCmdActiveTime = -1f;       // コントローラが最後に 0 でない指令を出していた時刻
    float cmdModelSpeed = 0f;            // 指令から求めた現在の実機の速度 (m/s)
    bool cmdWasUsed = false;
    float cmdFitSampleTimer = 0f, cmdFitTimer = 0f;
    readonly List<float> observedCmdStartRamps = new List<float>();
    bool cmdRampArmed = false;         // 指令が 0 の状態を見た (次に上がり始めたら測る)
    float cmdRampStartTime = -1f;      // 指令が 0 から上がり始めた時刻

    // 毎フレーム呼ぶ。速度指令で予測できるときは true
    bool UpdateCmdVel(float speed)
    {
        float now = Time.time;
        bool fresh = UseCmdVel && CmdVelSub != null && CmdVelSub.IsFresh(CmdVelTimeout);
        if (CmdVelSub != null && CmdVelSub.ReceiveCount != lastCmdReceiveCount)
        {
            lastCmdReceiveCount = CmdVelSub.ReceiveCount;
            cmdHistory.Add((now, Mathf.Min(Mathf.Abs(CmdVelSub.LinearX), MaxCruiseSpeed)));
            // 指令が途切れていた (待機中に Nav2 が指令を出さない場合) 後も、0 から上がり始めたとみなす
            if (cmdHistory.Count >= 2 && now - cmdHistory[cmdHistory.Count - 2].time > CmdVelTimeout) { cmdRampArmed = true; cmdRampStartTime = -1f; }
            if (LearnCmdStartRamp) UpdateCmdStartRampLearning(now, Mathf.Abs(CmdVelSub.LinearX));
            if (Mathf.Abs(CmdVelSub.LinearX) > CmdActiveThreshold || Mathf.Abs(CmdVelSub.AngularZ) > CmdActiveThreshold)
                lastCmdActiveTime = now;
        }
        while (cmdHistory.Count > 1 && cmdHistory[1].time < now - 5f) cmdHistory.RemoveAt(0);
        CmdLinear = CmdVelSub != null ? CmdVelSub.LinearX : 0f;

        if (!fresh || cmdHistory.Count == 0)
        {
            cmdFitBuffer.Clear();
            cmdWasUsed = false;
            UsingCmdVel = false;
            return false;
        }

        // 指令から求める現在の速度。使い始めは推定速度から始め、その後も推定速度へゆっくり寄せてずれをためない
        float dt = Time.deltaTime;
        if (!cmdWasUsed) cmdModelSpeed = speed;
        float tau = Mathf.Max(0.05f, CmdTimeConstant);
        cmdModelSpeed += (CmdAt(now - CmdDeadTime) - cmdModelSpeed) * (1f - Mathf.Exp(-dt / tau));
        cmdModelSpeed += (speed - cmdModelSpeed) * (1f - Mathf.Exp(-dt / 2f));
        cmdWasUsed = true;

        // むだ時間と時定数の学習
        if (LearnCmdVelResponse)
        {
            cmdFitSampleTimer += dt;
            while (cmdFitSampleTimer >= CmdFitInterval)
            {
                cmdFitSampleTimer -= CmdFitInterval;
                cmdFitBuffer.Add((CmdAt(now), speed));
            }
            int maxCount = Mathf.RoundToInt(CmdFitBufferTime / CmdFitInterval);
            if (cmdFitBuffer.Count > maxCount) cmdFitBuffer.RemoveRange(0, cmdFitBuffer.Count - maxCount);
            cmdFitTimer += dt;
            if (cmdFitTimer >= CmdFitPeriod)
            {
                cmdFitTimer = 0f;
                FitCmdResponse();
            }
        }

        // 経路を受信してから、コントローラがまだ動かし始めていなければ、位置だけによる発進予測を使う
        bool controllerActive = lastCmdActiveTime >= 0f && (PathSub == null || lastCmdActiveTime >= PathSub.LastReceivedTime);
        UsingCmdVel = controllerActive;
        return controllerActive;
    }

    // 発進時に指令が 0 から上がる速さを測る: 0 でなくなった時刻から、目標の値 (0.6 m/s と巡航速度の 7 割の小さい方) に届くまで
    void UpdateCmdStartRampLearning(float now, float cmd)
    {
        if (cmd <= CmdActiveThreshold)
        {
            cmdRampArmed = true;
            cmdRampStartTime = -1f;
            return;
        }
        if (!cmdRampArmed) return;
        if (cmdRampStartTime < 0f) { cmdRampStartTime = now; return; }
        float elapsed = now - cmdRampStartTime;
        if (elapsed > 5f) { cmdRampArmed = false; cmdRampStartTime = -1f; return; }   // ゆっくりすぎる・止まった: 測らない
        float target = Mathf.Min(0.6f, 0.7f * CruiseSpeed);
        if (cmd >= target && elapsed > 0.05f)
        {
            float rate = cmd / elapsed;
            if (rate > 0.05f && rate < 5f) CmdStartRamp = AddObservation(observedCmdStartRamps, rate);
            cmdRampArmed = false;
            cmdRampStartTime = -1f;
        }
    }

    // 時刻 t の指令 (前後方向の速さ m/s)。t が最新の受信より後なら最新の指令
    float CmdAt(float t)
    {
        if (cmdHistory.Count == 0) return 0f;
        for (int i = cmdHistory.Count - 1; i >= 0; i--)
            if (cmdHistory[i].time <= t) return cmdHistory[i].cmd;
        return cmdHistory[0].cmd;
    }

    // 指令から求める PredictTime 秒間の走行距離
    float CmdVelDistance(float now)
    {
        float tau = Mathf.Max(0.05f, CmdTimeConstant);
        const float step = 0.05f;
        // 最新の指令と、その変化率 (加速中は巡航速度まで、減速中は 0 まで変化が続くとみなす)
        float cmdNow = CmdAt(now);
        float window = Mathf.Max(0.1f, CmdSlopeWindow);
        float slope = ExtrapolateCmdRamp ? (cmdNow - CmdAt(now - window)) / window : 0f;
        float cap = Mathf.Min(Mathf.Max(CruiseSpeed, cmdNow), MaxCruiseSpeed);
        // 指令が上がっている途中 (巡航速度の 9 割未満) は、学習した発進時の上がる速さより遅くは見積もらない
        if (slope > 0f && cmdNow < 0.9f * cap) slope = Mathf.Max(slope, CmdStartRamp);
        float v = cmdModelSpeed, dist = 0f;
        for (float t = 0f; t < PredictTime - 1e-4f; t += step)
        {
            float h = Mathf.Min(step, PredictTime - t);
            float q = now - CmdDeadTime + t;
            float u;
            if (q <= now) u = CmdAt(q);   // むだ時間の間は、既に受信した指令に従う
            else
            {
                u = cmdNow + slope * (q - now);
                u = slope > 0f ? Mathf.Min(u, cap) : Mathf.Max(u, 0f);
            }
            v += (u - v) * (1f - Mathf.Exp(-h / tau));
            dist += v * h;
        }
        return dist;
    }

    // 記録した (指令, 推定速度) に合うむだ時間と時定数を格子探索で求める。
    // 推定速度は直近 SpeedWindow 秒の平均なので、モデルの速度も同じ窓で平均してから比べる
    void FitCmdResponse()
    {
        int n = cmdFitBuffer.Count;
        if (n < Mathf.RoundToInt(10f / CmdFitInterval)) return;
        float maxCmd = 0f;
        for (int i = 0; i < n; i++) maxCmd = Mathf.Max(maxCmd, cmdFitBuffer[i].cmd);
        if (maxCmd < 0.2f) return;   // ほとんど動いていない区間では学習しない

        int win = Mathf.Max(1, Mathf.RoundToInt(SpeedWindow / CmdFitInterval));
        float bestErr = float.MaxValue, bestL = CmdDeadTime, bestTau = CmdTimeConstant;
        float[] v = new float[n];
        for (int li = 0; li <= 15; li++)
        {
            float L = li * 0.1f;
            int shift = Mathf.RoundToInt(L / CmdFitInterval);
            for (int ti = 1; ti <= 30; ti++)
            {
                float tau = ti * 0.1f;
                float k = 1f - Mathf.Exp(-CmdFitInterval / tau);
                v[0] = cmdFitBuffer[0].speed;
                for (int i = 1; i < n; i++)
                {
                    float u = cmdFitBuffer[Mathf.Max(0, i - shift)].cmd;
                    v[i] = v[i - 1] + (u - v[i - 1]) * k;
                }
                float err = 0f, sum = 0f;
                for (int i = 0; i < n; i++)
                {
                    sum += v[i];
                    if (i >= win) sum -= v[i - win];
                    if (i < win + shift) continue;   // 初期値の影響が残る間は比べない
                    float e = sum / win - cmdFitBuffer[i].speed;
                    err += e * e;
                }
                if (err < bestErr) { bestErr = err; bestL = L; bestTau = tau; }
            }
        }
        CmdDeadTime = AddObservation(observedCmdDeadTimes, bestL);
        CmdTimeConstant = AddObservation(observedCmdTaus, bestTau);
    }

    // ---------------------------
    // 発進予測
    // 停止中に新しい経路を受信したら、StartDelay 後に実機が発進し、時定数 AccelTimeConstant で
    // StartCruiseSpeed まで加速すると仮定して、PredictTime 秒間の走行距離を求める。
    // 実測速度から求めた距離の方が大きければそちらを使う。
    // ---------------------------
    float ApplyStartPrediction(float speed, float measuredDistance, Vector3 currentPos)
    {
        float now = Time.time;
        if (LearnStartDelay || LearnAccelTimeConstant || LearnStartCruiseSpeed) UpdateStartDelayLearning(speed, currentPos, now);

        // 走行中の速度から巡航速度を学習
        if (LearnCruiseSpeed && !StartPredicting && speed > 0.5f * CruiseSpeed)
        {
            float k = 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.01f, CruiseLearnTimeConstant));
            CruiseSpeed += k * (Mathf.Min(speed, MaxCruiseSpeed) - CruiseSpeed);
        }

        if (!PredictStartOnPathReceive)
        {
            StartPredicting = false;
            return measuredDistance;
        }

        // 新しい経路を受信した瞬間に停止中（または停止直前の減速中）なら、発進予測を開始
        if (PathSub.ReceiveCount != lastPathReceiveCount)
        {
            lastPathReceiveCount = PathSub.ReceiveCount;
            if (speed < StartTriggerSpeedRatio * CruiseSpeed)
            {
                StartPredicting = true;
                predictedStartTime = PathSub.LastReceivedTime + StartDelay;
                startArcBase = arcLength;
                startAlongBase = MachineAlongPath(currentPos);
                // まだ動いている間の受信は、走行中の計画し直しとみなす
                ReplanWhileMoving = TreatMovingReceiveAsReplan && speed >= StoppedSpeed;

                // 発進遅れの学習を開始
                delayLearning = true;
                stopSeen = false;
                learnRxTime = PathSub.LastReceivedTime;
                learnRotDuration = 0f;

                // 経路の向きとの差が大きければ、その場旋回が終わってから発進する
                RotatingBeforeStart = false;
                if (PredictRotateBeforeStart && TryPathDirection(currentPos, out Vector3 pathDir))
                {
                    float err = HeadingError(pathDir);
                    StartHeadingError = err;
                    if (err > ShimAngularDistThresholdDeg)
                    {
                        RotatingBeforeStart = true;
                        rotStartTime = -1f;
                        rotRxPos = currentPos;
                        rotRxFwd = MachineForward();
                        rotPathDir = pathDir;
                        ReplanWhileMoving = false;   // 旋回してから発進する
                    }
                }

                // 計画し直しは停止からの発進ではないので、発進遅れの予測・学習に使わない
                if (ReplanWhileMoving)
                {
                    predictedStartTime = PathSub.LastReceivedTime;
                    delayLearning = false;
                }
            }
        }

        if (!StartPredicting) return measuredDistance;

        if (RotatingBeforeStart)
        {
            UpdateRotationBeforeStart(now, currentPos);
            // 旋回が終わったら、そこからの走行距離で進み具合を見る (旋回中の位置の動きは数えない)
            if (!RotatingBeforeStart) { startArcBase = arcLength; startAlongBase = MachineAlongPath(currentPos); }
        }

        // 巡航速度近くまで加速したら、実測速度による予測に戻す (旋回中の見かけの速度では戻さない)
        if (!RotatingBeforeStart && speed >= 0.8f * StartCruiseSpeed)
        {
            StartPredicting = false;
            return measuredDistance;
        }
        // 予定時刻を過ぎても動き出さなければ取り消す
        if (now > predictedStartTime + StartGiveUpTime && speed < StoppedSpeed)
        {
            StartPredicting = false;
            return measuredDistance;
        }

        float modelDistance;
        if (ReplanWhileMoving && !RotatingBeforeStart)
        {
            // 走行中の計画し直し: 発進遅れなしで、今の速度から StartCruiseSpeed まで加速する
            float tau = Mathf.Max(0.01f, AccelTimeConstant);
            float v0 = Mathf.Clamp(speed, 0f, StartCruiseSpeed);
            modelDistance = StartCruiseSpeed * PredictTime - (StartCruiseSpeed - v0) * tau * (1f - Mathf.Exp(-PredictTime / tau));
        }
        else
        {
            // 発進からの経過時間。予定より発進が遅れていれば、実際に進んだ距離に見合う経過時間に合わせる
            float elapsed = now - predictedStartTime;
            if (AlignStartToProgress && elapsed > 0f && !RotatingBeforeStart)
            {
                // 進み具合は経路に沿った前向きの移動量で数える (逆向きの動きや位置の飛びを進んだと数えない)。
                // 経路が使えないときだけ、向きを区別しない走行距離を使う
                float along = MachineAlongPath(currentPos);
                float progress = (!float.IsNaN(along) && !float.IsNaN(startAlongBase))
                    ? Mathf.Max(0f, along - startAlongBase)
                    : Mathf.Max(0f, arcLength - startArcBase);
                elapsed = Mathf.Min(elapsed, TimeToTravel(progress, AccelTimeConstant, StartCruiseSpeed));
            }
            float a = Mathf.Max(0f, elapsed);
            float b = Mathf.Max(0f, elapsed + PredictTime);
            modelDistance = AccelDistance(b) - AccelDistance(a);
        }
        // 旋回中は旋回軸と位置の基準点がずれていると位置が動いて速度が出るが、前には進んでいないので実測速度は使わない
        if (RotatingBeforeStart) return modelDistance;
        return Mathf.Max(measuredDistance, modelDistance);
    }

    // ---------------------------
    // 発進前のその場旋回 (Nav2 Rotation Shim Controller)
    // 経路を受け取ると、機械の向きと経路の向き (始点から ShimForwardSamplingDistance 以上離れた最初の点への方向) の差が
    // ShimAngularDistThresholdDeg を超えていればその場で旋回し、差がしきい値以下になった時点で通常の制御に移って発進する。
    // 毎フレーム実際の向きから残りの角度を求め、発進時刻 = 旋回の終わる時刻 として予測する。
    // ---------------------------
    void UpdateRotationBeforeStart(float now, Vector3 currentPos)
    {
        Vector3 fwd = MachineForward();
        if (fwd.sqrMagnitude < 1e-6f)
        {
            RotatingBeforeStart = false;
            return;
        }
        float err = HeadingError(rotPathDir);
        StartHeadingError = err;
        float yawChange = Vector3.Angle(rotRxFwd, fwd);   // 受信時からの実際の向きの変化 (deg)

        // 旋回の開始を検出 (実際の向きの変化で判定)
        if (rotStartTime < 0f && yawChange >= RotateDetectAngle)
        {
            rotStartTime = now - RotateDetectAngle / Mathf.Max(1f, RotateSpeed);
            rotStartFwd = rotRxFwd;
        }

        // 向きをほとんど変えずに動き出した、または車体の前後方向に 0.4 m 以上動いた
        // (後退やカーブしながらの走行で経路をたどった等): 旋回の仮定をやめる
        Vector3 moved = currentPos - rotRxPos; moved.y = 0f;
        float alongBody = Mathf.Abs(Vector3.Dot(moved, fwd.normalized));
        if ((moved.magnitude > 0.5f && yawChange < 10f) || alongBody > 0.4f)
        {
            RotatingBeforeStart = false;
            predictedStartTime = Mathf.Min(predictedStartTime, now);
            return;
        }

        float remaining = err - ShimAngularDistThresholdDeg;
        if (remaining <= 0f)
        {
            // 旋回が終わった: ここから発進する
            RotatingBeforeStart = false;
            predictedStartTime = now;
            if (rotStartTime >= 0f)
            {
                float dur = now - rotStartTime;
                learnRotDuration = dur;
                if (LearnRotateSpeed && dur > 0.2f)
                {
                    float observed = Vector3.Angle(rotStartFwd, fwd) / dur;
                    if (observed > 2f && observed < 180f)
                        RotateSpeed = AddObservation(observedRotateSpeeds, observed);
                }
            }
            return;
        }

        float rotateTime = remaining / Mathf.Max(1f, RotateSpeed);
        if (rotStartTime < 0f)
        {
            // まだ旋回が始まっていない: 発進遅れの後に旋回が始まる
            predictedStartTime = Mathf.Max(now, learnRxTime + StartDelay) + rotateTime;

            // 遅れを大きく過ぎても旋回しなければ、旋回の仮定をやめる
            if (now > learnRxTime + StartDelay + StartCancelTime + 2f)
            {
                RotatingBeforeStart = false;
                predictedStartTime = now;
            }
        }
        else
        {
            predictedStartTime = now + rotateTime;
        }
    }

    // 経路の向き。Rotation Shim と同じく、経路の始点から ShimForwardSamplingDistance 以上離れた
    // 最初の点 (なければ終点) への、機械の位置からの方向 (水平)
    bool TryPathDirection(Vector3 currentPos, out Vector3 dir)
    {
        dir = Vector3.zero;
        List<Vector3> path = PathSub.PathPoints;
        if (path == null || path.Count < 2) return false;

        Vector3 p0 = path[0];
        Vector3 sample = path[path.Count - 1];
        for (int i = 1; i < path.Count; i++)
        {
            if (HorizontalDistance(path[i], p0) >= ShimForwardSamplingDistance) { sample = path[i]; break; }
        }

        Vector3 localPos = currentPos - Reference.transform.position;
        dir = sample - localPos; dir.y = 0f;
        return dir.sqrMagnitude > 1e-6f && MachineForward().sqrMagnitude > 1e-6f;
    }

    // 機械の向きと方向 dir の差 (deg)。ShimAllowReverse なら後ろ向きとの差も考え、小さい方 (0〜90)
    float HeadingError(Vector3 dir)
    {
        float errDeg = Vector3.Angle(MachineForward(), dir);
        if (ShimAllowReverse && errDeg > 90f) errDeg = 180f - errDeg;
        return errDeg;
    }

    // 機械の前方向 (水平、RotationOffsetY を考慮)
    Vector3 MachineForward()
    {
        Vector3 fwd = MachinePoseSubscriber.MapMachineRotation * Quaternion.Euler(0f, -RotationOffsetY, 0f) * Vector3.forward;
        fwd.y = 0f;
        return fwd;
    }

    // ---------------------------
    // 発進モデル (発進遅れ・加速の時定数・到達速度) の学習
    // 経路受信後にいったん停止し、そこから 0.3 / 1.0 / 3.0 m 動いた時刻 t1, t2, t3 (受信からの経過時間) を測る。
    //   時定数 τ と到達速度 Vc : 加速モデルでの到達時間の差が (t2 - t1), (t3 - t2) に最も合う組
    //   発進遅れ               : t1 から、そのモデルで 0.3 m 進むのにかかる時間を引いたもの
    // 1 回ごとの値はばらつくので、それぞれ直近の観測の中央値を使う
    // ---------------------------
    const float StartDetectDistance = 0.3f;
    const float StartDetectDistance2 = 1.0f;
    const float StartDetectDistance3 = 3.0f;
    const int LearnHistorySize = 9;   // 直近この回数の観測の中央値を使う（たまに長く待つ発進などの外れ値対策）
    const float DelayLearnTimeout = 12f;
    readonly List<float> observedDelays = new List<float>();
    readonly List<float> observedTaus = new List<float>();
    readonly List<float> observedStartCruise = new List<float>();
    float learnT1 = -1f, learnT2 = -1f;

    void UpdateStartDelayLearning(float speed, Vector3 currentPos, float now)
    {
        if (!delayLearning) return;
        // 旋回にかかった時間は打ち切りまでの時間に含めない
        if (!RotatingBeforeStart && now - learnRxTime - learnRotDuration > DelayLearnTimeout)
        {
            FinishPartialLearning();
            delayLearning = false;
            return;
        }

        if (!stopSeen)
        {
            if (speed < StoppedSpeed)
            {
                stopSeen = true;
                stopPos = currentPos;
                learnT1 = learnT2 = -1f;
            }
            return;
        }
        // 発進前の旋回中は、旋回による位置の動きを発進と取り違えないよう基準位置を更新し続ける
        if (RotatingBeforeStart) { stopPos = currentPos; learnT1 = learnT2 = -1f; return; }

        float moved = HorizontalDistance(currentPos, stopPos);
        float elapsed = now - learnRxTime;
        // 停止中の位置の揺れで基準がずれないよう、まだ遅い間は停止位置を更新
        if (learnT1 < 0f && speed < StoppedSpeed && moved < 0.05f) stopPos = currentPos;

        if (learnT1 < 0f) { if (moved >= StartDetectDistance) learnT1 = elapsed; return; }
        if (learnT2 < 0f) { if (moved >= StartDetectDistance2) learnT2 = elapsed; return; }
        if (moved >= StartDetectDistance3)
        {
            FitStartModel(learnT1, learnT2, elapsed);
            delayLearning = false;
        }
    }

    // 3 点がそろった: 時定数・到達速度・遅れを同時に求める (格子探索)
    void FitStartModel(float t1, float t2, float t3)
    {
        float tauLo = LearnAccelTimeConstant ? MinAccelTimeConstant : AccelTimeConstant;
        float tauHi = LearnAccelTimeConstant ? MaxAccelTimeConstant : AccelTimeConstant;
        float vcLo = LearnStartCruiseSpeed ? 0.2f : StartCruiseSpeed;
        float vcHi = LearnStartCruiseSpeed ? MaxCruiseSpeed : StartCruiseSpeed;

        float bestErr = float.MaxValue, bestTau = AccelTimeConstant, bestVc = StartCruiseSpeed;
        for (float tau = tauLo; tau <= tauHi + 1e-4f; tau += 0.1f)
        {
            for (float vc = vcLo; vc <= vcHi + 1e-4f; vc += 0.05f)
            {
                float a = TimeToTravel(StartDetectDistance, tau, vc);
                float b = TimeToTravel(StartDetectDistance2, tau, vc);
                float c = TimeToTravel(StartDetectDistance3, tau, vc);
                float e1 = (b - a) - (t2 - t1), e2 = (c - b) - (t3 - t2);
                float err = e1 * e1 + e2 * e2;
                if (err < bestErr) { bestErr = err; bestTau = tau; bestVc = vc; }
            }
        }

        if (LearnAccelTimeConstant) AccelTimeConstant = AddObservation(observedTaus, bestTau);
        if (LearnStartCruiseSpeed) StartCruiseSpeed = AddObservation(observedStartCruise, bestVc);
        AddDelayObservation(t1 - learnRotDuration - TimeToTravel(StartDetectDistance, bestTau, bestVc));
    }

    // 3 m に届く前に打ち切られた: 得られた点の分だけ、現在のモデルで学習
    void FinishPartialLearning()
    {
        if (learnT2 >= 0f && LearnAccelTimeConstant)
            AccelTimeConstant = AddObservation(observedTaus, SolveTau(learnT2 - learnT1));
        if (learnT1 >= 0f)
            AddDelayObservation(learnT1 - learnRotDuration - TimeToTravel(StartDetectDistance, AccelTimeConstant, StartCruiseSpeed));
    }

    void AddDelayObservation(float observed)
    {
        // 負の値はモデルが合わなかった回。捨てると中央値が大きい側に偏るので、0 として数える
        if (!LearnStartDelay || observed < -1.5f || observed > 5f) return;
        StartDelay = AddObservation(observedDelays, Mathf.Max(0f, observed));
    }

    static float AddObservation(List<float> history, float value)
    {
        history.Add(value);
        if (history.Count > LearnHistorySize) history.RemoveAt(0);
        return Median(history);
    }

    // 現在の到達速度で、0.3 m と 1.0 m の到達時間の差が dt になる時定数 (二分法。τ が大きいほど差は大きい)
    float SolveTau(float dt)
    {
        float lo = MinAccelTimeConstant, hi = MaxAccelTimeConstant;
        for (int i = 0; i < 30; i++)
        {
            float mid = 0.5f * (lo + hi);
            float d = TimeToTravel(StartDetectDistance2, mid, StartCruiseSpeed) - TimeToTravel(StartDetectDistance, mid, StartCruiseSpeed);
            if (d < dt) lo = mid; else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    static float Median(List<float> values)
    {
        var sorted = new List<float>(values);
        sorted.Sort();
        int n = sorted.Count;
        return (n % 2 == 1) ? sorted[n / 2] : 0.5f * (sorted[n / 2 - 1] + sorted[n / 2]);
    }

    // 加速モデルで距離 dist を進むのにかかる時間 (二分法)
    static float TimeToTravel(float dist, float tau, float vc)
    {
        if (vc <= 1e-3f) return 0f;
        float lo = 0f, hi = 60f;
        for (int i = 0; i < 30; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (AccelDistance(mid, tau, vc) < dist) lo = mid; else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    // 発進から x 秒間の走行距離 (v(t) = Vc (1 - exp(-t/τ)) の積分)
    float AccelDistance(float x) => AccelDistance(x, AccelTimeConstant, StartCruiseSpeed);

    static float AccelDistance(float x, float tau, float vc)
    {
        tau = Mathf.Max(0.01f, tau);
        return vc * (x - tau * (1f - Mathf.Exp(-x / tau)));
    }

    // ---------------------------
    // 点 p を経路の線分に (水平面で) 射影し、最も近い線分番号・線分内の位置 (0〜1)・射影点を返す
    // ---------------------------
    static void ProjectOnPath(Vector3 p, List<Vector3> path, out int seg, out float segT, out Vector3 proj)
        => ProjectOnPath(p, path, out seg, out segT, out proj, out _);

    // behindStart: 最も近いのが最初の線分で、実機が始点より手前 (線分の延長上) にいるとき、その手前の距離 (m)。それ以外は 0
    static void ProjectOnPath(Vector3 p, List<Vector3> path, out int seg, out float segT, out Vector3 proj, out float behindStart)
    {
        seg = 0; segT = 0f; proj = path[0]; behindStart = 0f;
        float best = float.MaxValue;
        float rawT0 = 0f, len0 = 0f;
        for (int i = 0; i < path.Count - 1; i++)
        {
            Vector3 a = path[i], b = path[i + 1];
            float abx = b.x - a.x, abz = b.z - a.z;
            float len2 = abx * abx + abz * abz;
            float rawT = len2 > 1e-8f ? ((p.x - a.x) * abx + (p.z - a.z) * abz) / len2 : 0f;
            if (i == 0) { rawT0 = rawT; len0 = Mathf.Sqrt(len2); }
            float t = Mathf.Clamp01(rawT);
            Vector3 q = Vector3.Lerp(a, b, t);
            float dx = p.x - q.x, dz = p.z - q.z;
            float d2 = dx * dx + dz * dz;
            if (d2 < best)
            {
                best = d2; seg = i; segT = t; proj = q;
            }
        }
        if (seg == 0 && rawT0 < 0f) behindStart = -rawT0 * len0;
    }

    // 経路に沿った実機の位置 (始点からの水平距離 m。始点より手前は負)。経路が使えなければ NaN
    float MachineAlongPath(Vector3 currentPos)
    {
        if (PathSub == null || Reference == null) return float.NaN;
        List<Vector3> path = PathSub.PathPoints;
        if (path == null || path.Count < 2) return float.NaN;
        ProjectOnPath(currentPos - Reference.transform.position, path, out int seg, out float segT, out _, out float behind);
        if (behind > 0f) return -behind;
        float s = 0f;
        for (int i = 0; i < seg; i++) s += HorizontalDistance(path[i], path[i + 1]);
        return s + segT * HorizontalDistance(path[seg], path[seg + 1]);
    }

    // ---------------------------
    // 線分 seg の位置 segT から、経路に沿って distance (水平距離) だけ進んだ点を返す。経路の終点で止まる
    // ---------------------------
    static Vector3 AdvanceAlongPath(List<Vector3> path, int seg, float segT, float distance, out int outSeg, out float outT)
    {
        outSeg = seg; outT = segT;
        float remaining = Mathf.Max(0f, distance);
        for (int i = seg; i < path.Count - 1; i++)
        {
            float len = HorizontalDistance(path[i], path[i + 1]);
            float startT = (i == seg) ? segT : 0f;
            float left = len * (1f - startT);
            if (remaining <= left && len > 1e-6f)
            {
                outSeg = i;
                outT = startT + remaining / len;
                return Vector3.Lerp(path[i], path[i + 1], outT);
            }
            remaining -= left;
        }
        outSeg = Mathf.Max(0, path.Count - 2);
        outT = 1f;
        return path[path.Count - 1];
    }

    // 線分 seg の右方向 (水平面, 単位ベクトル)
    static Vector3 SegmentRight(List<Vector3> path, int seg)
    {
        seg = Mathf.Clamp(seg, 0, path.Count - 2);
        Vector3 dir = path[seg + 1] - path[seg];
        dir.y = 0f;
        if (dir.sqrMagnitude < 1e-8f) return Vector3.zero;
        return Vector3.Cross(Vector3.up, dir.normalized);
    }

    // ---------------------------
    // 車体の前後・左右の4点で terrain の高さを取り、その面に合わせる傾きを返す
    // （1点の法線だと細かい凹凸に引っ張られるので、車体サイズで平均化する）
    // ---------------------------
    Quaternion CalcTerrainTilt(Vector3 center, Quaternion yaw)
    {
        Terrain terrain = FieldManager != null ? FieldManager.terrain : null;
        if (terrain == null) return Quaternion.identity;

        // モデルの前方向（RotationOffsetY を考慮）と右方向。水平面上
        Vector3 fwd = yaw * Quaternion.Euler(0f, -RotationOffsetY, 0f) * Vector3.forward;
        fwd.y = 0f;
        if (fwd.sqrMagnitude < 1e-6f) return Quaternion.identity;
        fwd.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, fwd);

        float L = Mathf.Max(0.1f, TerrainSampleHalfLength);
        float W = Mathf.Max(0.1f, TerrainSampleHalfWidth);
        float hF = terrain.SampleHeight(center + fwd * L);
        float hB = terrain.SampleHeight(center - fwd * L);
        float hR = terrain.SampleHeight(center + right * W);
        float hL = terrain.SampleHeight(center - right * W);

        Vector3 slopeFwd = fwd * (2f * L) + Vector3.up * (hF - hB);
        Vector3 slopeRight = right * (2f * W) + Vector3.up * (hR - hL);
        Vector3 normal = Vector3.Cross(slopeFwd, slopeRight).normalized; // Unity(左手系)では forward x right = up
        if (normal.y <= 0f) return Quaternion.identity;

        Quaternion tilt = Quaternion.FromToRotation(Vector3.up, normal);
        float angle = Quaternion.Angle(Quaternion.identity, tilt);
        if (MaxTiltDeg > 0f && angle > MaxTiltDeg)
            tilt = Quaternion.Slerp(Quaternion.identity, tilt, MaxTiltDeg / angle);
        return tilt;
    }

    // ---------------------------
    // 実機の車体のヨー角だけを取り出す（傾きは無視）
    // ---------------------------
    bool TryGetMachineYaw(out Quaternion yaw)
    {
        yaw = Quaternion.identity;
        Quaternion q = MachinePoseSubscriber.MapMachineRotation;
        // まだ姿勢を受信していない (0,0,0,0) 場合は使わない
        if (q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w < 1e-6f) return false;

        Vector3 fwd = q * Vector3.forward;
        fwd.y = 0f;
        if (fwd.sqrMagnitude < 1e-6f) return false;
        yaw = Quaternion.LookRotation(fwd.normalized, Vector3.up);
        return true;
    }

    // ---------------------------
    // 実機の移動方向と車体の前方向を比べ、後ろ向きに走っているかを判定
    // （低速時は判定を更新せず前回値を保持）
    // ---------------------------
    void UpdateReversing(float speed)
    {
        if (history.Count < 2 || speed < DirectionDetectMinSpeed)
        {
            reverseCandidateTime = 0f;
            return;
        }

        Vector3 move = history[history.Count - 1].pos - history[0].pos;
        move.y = 0f;

        // プレビューの向きの決め方 (LookRotation(t) * Euler(0, RotationOffsetY, 0)) と整合する
        // モデルの「前」を、実機の姿勢から求める
        Vector3 machineFront = MachinePoseSubscriber.MapMachineRotation
                             * Quaternion.Euler(0f, -RotationOffsetY, 0f) * Vector3.forward;
        machineFront.y = 0f;

        if (move.sqrMagnitude < 1e-6f || machineFront.sqrMagnitude < 1e-6f) return;

        float dot = Vector3.Dot(move.normalized, machineFront.normalized);
        // 横向きに近い（|cos| が小さい）ときは判定しない
        if (Mathf.Abs(dot) < DirectionDotThreshold)
        {
            reverseCandidateTime = 0f;
            return;
        }

        bool candidate = dot < 0f;
        if (candidate == IsReversing)
        {
            reverseCandidateTime = 0f;
            return;
        }

        // 逆の判定が一定時間続いたときだけ切り替える
        reverseCandidateTime += Time.deltaTime;
        if (reverseCandidateTime >= ReverseSwitchHoldTime)
        {
            IsReversing = candidate;
            reverseCandidateTime = 0f;
        }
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
