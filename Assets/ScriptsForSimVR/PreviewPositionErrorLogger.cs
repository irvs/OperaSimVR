using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

/// <summary>
/// PreviewAndPlay モードで、実機の位置とプレビュー(予測)モデルの位置の誤差を毎フレーム CSV に記録する。
/// 実機 (PoseSubscriber を持つオブジェクト) にアタッチする。
///
/// 出力する誤差
///   instant_*  : 同時刻の誤差   |preview(t)     - actual(t)|  … 画面上で見えているずれ
///   predict_*  : 予測誤差       |preview(t - T) - actual(t)|  … T 秒前に出した予測が実際に当たったか
///                (T = PreviewForCruise.PredictTime。preview(t - T) は記録した履歴から線形補間)
///   *_xz       : 水平距離 (m)。プレビューの高さは terrain から求めているので、通常はこちらで評価する
///   *_3d       : 3次元距離 (m)
///   predict_err_lon / lat : 予測誤差を実機基準 (実機位置が原点、車体前方 +lon、右 +lat) に分解した成分 (m)
///   predict_err_lon_travel: lon を進行方向基準にしたもの (後退中は符号反転)。+ で予測が先行 (行き過ぎ)
///   path_age              : 最後に経路を受信してからの経過時間 (s)。発進までの遅れの計測用
///   start_predicting      : PreviewForCruise が発進予測中なら 1
///   estimated_speed       : PreviewForCruise の推定速度 (m/s)
///   start_delay / cruise_speed / accel_tau : PreviewForCruise が学習した発進遅れ (s)・巡航速度 (m/s)・加速の時定数 (s)
///   start_cruise_speed    : PreviewForCruise が学習した発進後の到達速度 (m/s)
///   pose_stamp            : 最後に受信した実機姿勢の header.stamp (s)。0 以下なら stamp なし
///   using_pose_stamp      : PreviewForCruise が速度推定に header.stamp を使っていれば 1
///   heading_err           : 経路の向きと機械の向きの差 (deg)。発進予測の開始時と発進前の旋回中に更新される
///   rotating_before_start : 発進前のその場旋回を待っていれば 1
///   rotate_speed          : PreviewForCruise が学習したその場旋回の角速度 (deg/s)
///   replan_while_moving   : 走行中に受信した経路 (計画し直し) として予測していれば 1
///   cmd_linear            : 最後に受信した前後方向の速度指令 cmd_vel (m/s, 後退は負。CmdVelSubscriber がなければ 0)
///   using_cmd_vel         : 速度指令から予測していれば 1 (0 なら位置だけによる予測)
///   cmd_dead_time         : 指令から実機が反応するまでのむだ時間 (s, 学習値)
///   cmd_tau               : 指令に対する速度の応答の時定数 (s, 学習値)
///   cmd_start_ramp        : 発進時に指令が 0 から上がる速さ (m/s², 学習値)
/// </summary>
public class PreviewPositionErrorLogger : MonoBehaviour
{
    [Tooltip("記録を行うか")]
    public bool Recording = true;

    [Tooltip("記録間隔 (s)。0 で毎フレーム")]
    public float SampleInterval = 0f;

    [Tooltip("出力フォルダ。空ならプロジェクト直下の EvaluationLogs")]
    public string OutputDirectory = "";

    [Tooltip("ファイル名の先頭 (後ろに日時が付く)")]
    public string FilePrefix = "preview_error";

    [Header("確認用 (読み取り専用)")]
    public float LastInstantErrorXZ;
    public float LastPredictErrorXZ;
    public float LastPredictErrorLongitudinal;
    public float LastPredictErrorLateral;
    public string CurrentFilePath;

    PoseSubscriber machinePose;
    ModeSelector mode;
    PreviewForCruise preview;
    StreamWriter writer;
    float sampleTimer;
    float searchTimer;
    int linesSinceFlush;

    // 予測誤差用: プレビュー位置の履歴
    readonly List<(float time, Vector3 pos)> previewHistory = new List<(float, Vector3)>();

    static readonly CultureInfo IC = CultureInfo.InvariantCulture;

    void Start()
    {
        machinePose = GetComponent<PoseSubscriber>();
        GameObject selector = GameObject.Find("FieldManager");
        if (selector != null) mode = selector.GetComponent<ModeSelector>();
        if (machinePose == null) Debug.LogWarning("[PreviewPositionErrorLogger] PoseSubscriber が見つかりません: " + name);
    }

    // PreviewForCruise / PoseSubscriber の Update 後に値を取るため LateUpdate
    void LateUpdate()
    {
        bool active = Recording
                   && machinePose != null
                   && mode != null
                   && mode.WhichMode == ModeSelector.ModeOption.PreviewAndPlay;
        if (!active)
        {
            CloseFile();
            return;
        }

        if (preview == null && !FindPreview()) return;

        // 実機の姿勢をまだ受信していない間は記録しない
        Quaternion q = machinePose.MapMachineRotation;
        if (q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w < 1e-6f) return;

        float now = Time.time;
        Vector3 previewPos = preview.transform.position;
        Vector3 actualPos = machinePose.MapMachinePosition;

        // 履歴は毎フレーム保持（補間精度のため）。PredictTime + 余裕分だけ残す
        previewHistory.Add((now, previewPos));
        float keep = preview.PredictTime + 2f;
        int remove = 0;
        while (remove < previewHistory.Count - 2 && now - previewHistory[remove + 1].time > keep) remove++;
        if (remove > 0) previewHistory.RemoveRange(0, remove);

        if (SampleInterval > 0f)
        {
            sampleTimer += Time.deltaTime;
            if (sampleTimer < SampleInterval) return;
            sampleTimer -= SampleInterval;
        }

        if (writer == null) OpenFile();

        float instXZ = HorizontalDistance(previewPos, actualPos);
        float inst3D = Vector3.Distance(previewPos, actualPos);
        LastInstantErrorXZ = instXZ;

        string predCols;
        if (TryGetPreviewAt(now - preview.PredictTime, out Vector3 pastPreview))
        {
            float predXZ = HorizontalDistance(pastPreview, actualPos);
            float pred3D = Vector3.Distance(pastPreview, actualPos);
            LastPredictErrorXZ = predXZ;
            predCols = string.Join(",", F(pastPreview.x), F(pastPreview.y), F(pastPreview.z), F(predXZ), F(pred3D));

            // 実機基準 (実機の位置を原点、車体前方を +前後 / 右を +左右) で見た予測誤差
            if (TryGetMachineAxes(out Vector3 fwd, out Vector3 right))
            {
                Vector3 d = pastPreview - actualPos;
                d.y = 0f;
                float lon = Vector3.Dot(d, fwd);    // + : 予測が実機より車体前方にある
                float lat = Vector3.Dot(d, right);  // + : 予測が実機より右にある
                float lonTravel = preview.IsReversing ? -lon : lon; // + : 予測が進行方向に先行 (行き過ぎ)
                LastPredictErrorLongitudinal = lon;
                LastPredictErrorLateral = lat;
                predCols += "," + string.Join(",", F(lon), F(lat), F(lonTravel));
            }
            else
            {
                predCols += ",,,";
            }
        }
        else
        {
            predCols = ",,,,,,,"; // まだ T 秒分の履歴がない
        }

        bool pathValid = preview.enabled && IsPathValid();

        writer.WriteLine(string.Join(",",
            now.ToString("F4", IC),
            DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", IC),
            F(actualPos.x), F(actualPos.y), F(actualPos.z),
            F(previewPos.x), F(previewPos.y), F(previewPos.z),
            F(instXZ), F(inst3D),
            predCols,
            F(preview.PredictTime),
            pathValid ? "1" : "0",
            preview.IsReversing ? "1" : "0",
            PathAge(now),
            preview.StartPredicting ? "1" : "0",
            F(preview.EstimatedSpeed),
            F(preview.StartDelay),
            F(preview.CruiseSpeed),
            F(preview.AccelTimeConstant),
            F(preview.StartCruiseSpeed),
            machinePose != null ? machinePose.LastPoseStamp.ToString("F4", IC) : "",
            preview.UsingPoseStamp ? "1" : "0",
            F(preview.StartHeadingError),
            preview.RotatingBeforeStart ? "1" : "0",
            F(preview.RotateSpeed),
            preview.ReplanWhileMoving ? "1" : "0",
            F(preview.CmdLinear),
            preview.UsingCmdVel ? "1" : "0",
            F(preview.CmdDeadTime),
            F(preview.CmdTimeConstant),
            F(preview.CmdStartRamp)));

        if (++linesSinceFlush >= 30)
        {
            writer.Flush();
            linesSinceFlush = 0;
        }
    }

    bool FindPreview()
    {
        searchTimer -= Time.deltaTime;
        if (searchTimer > 0f) return false;
        searchTimer = 0.5f;

        foreach (var p in FindObjectsOfType<PreviewForCruise>())
        {
            if (p.SubscriberObject == gameObject)
            {
                preview = p;
                previewHistory.Clear();
                return true;
            }
        }
        return false;
    }

    // 最後に経路を受信してからの経過時間 (s)。未受信なら空欄
    string PathAge(float now)
    {
        var path = GetComponent<PathSubscriber>();
        if (path == null || path.LastReceivedTime < 0f) return "";
        return F(now - path.LastReceivedTime);
    }

    bool IsPathValid()
    {
        var path = GetComponent<PathSubscriber>();
        return path != null && path.PathPoints != null && path.PathPoints.Count >= 2;
    }

    // 実機の車体前方・右方向 (水平面)。PreviewForCruise.UpdateReversing と同じく RotationOffsetY で前方を補正する
    bool TryGetMachineAxes(out Vector3 fwd, out Vector3 right)
    {
        fwd = machinePose.MapMachineRotation
            * Quaternion.Euler(0f, -preview.RotationOffsetY, 0f) * Vector3.forward;
        fwd.y = 0f;
        right = Vector3.zero;
        if (fwd.sqrMagnitude < 1e-6f) return false;
        fwd.Normalize();
        right = Vector3.Cross(Vector3.up, fwd); // Unity (左手系) で up x forward = right
        return true;
    }

    // 履歴から時刻 t のプレビュー位置を線形補間で求める
    bool TryGetPreviewAt(float t, out Vector3 pos)
    {
        pos = Vector3.zero;
        if (previewHistory.Count < 2 || t < previewHistory[0].time) return false;

        for (int i = previewHistory.Count - 1; i > 0; i--)
        {
            var a = previewHistory[i - 1];
            var b = previewHistory[i];
            if (a.time <= t && t <= b.time)
            {
                float dt = b.time - a.time;
                pos = dt > 1e-6f ? Vector3.Lerp(a.pos, b.pos, (t - a.time) / dt) : b.pos;
                return true;
            }
        }
        return false;
    }

    void OpenFile()
    {
        string dir = string.IsNullOrEmpty(OutputDirectory)
            ? Path.Combine(Directory.GetParent(Application.dataPath).FullName, "EvaluationLogs")
            : OutputDirectory;
        Directory.CreateDirectory(dir);
        CurrentFilePath = Path.Combine(dir, $"{FilePrefix}_{name}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        writer = new StreamWriter(CurrentFilePath, false, new System.Text.UTF8Encoding(false));
        writer.WriteLine("time,utc," +
                         "actual_x,actual_y,actual_z," +
                         "preview_x,preview_y,preview_z," +
                         "instant_err_xz,instant_err_3d," +
                         "past_preview_x,past_preview_y,past_preview_z," +
                         "predict_err_xz,predict_err_3d," +
                         "predict_err_lon,predict_err_lat,predict_err_lon_travel," +
                         "predict_time,path_valid,reversing," +
                         "path_age,start_predicting,estimated_speed,start_delay,cruise_speed,accel_tau,start_cruise_speed,pose_stamp,using_pose_stamp,heading_err,rotating_before_start,rotate_speed,replan_while_moving,cmd_linear,using_cmd_vel,cmd_dead_time,cmd_tau,cmd_start_ramp");
        linesSinceFlush = 0;
        sampleTimer = 0f;
        Debug.Log("[PreviewPositionErrorLogger] 記録開始: " + CurrentFilePath);
    }

    void CloseFile()
    {
        if (writer == null) return;
        writer.Flush();
        writer.Close();
        writer = null;
        preview = null; // モード切替でプレビューは破棄されるので次回探し直す
        previewHistory.Clear();
        Debug.Log("[PreviewPositionErrorLogger] 記録終了: " + CurrentFilePath);
    }

    void OnDisable() => CloseFile();
    void OnApplicationQuit() => CloseFile();

    static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    static string F(float v) => v.ToString("F4", IC);
}
