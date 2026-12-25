using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

/// <summary>
/// PreviewAndPlay モードで、油圧ショベル実機の関節角とプレビュー(予測)モデルの関節角の誤差を毎フレーム CSV に記録する。
/// 実機 (JointSubscriber を持つオブジェクト) にアタッチする。プレビューは PrevForBackhoe を想定。
///
/// 関節の順番は swing, boom, arm, bucket。角度はすべてトピックと同じ定義 (オフセット適用前) を deg に直したもの。
/// swing の角度 (actual / preview / past_preview) は -180〜180° に折り返して記録する。
/// 誤差はすべて符号付きで「プレビュー − 実機」(deg)。swing は ±180° に折り返す。
///   inst_err_*  : 同時刻の誤差   preview(t)     - actual(t)  … 画面上で見えているずれ
///   pred_err_*  : 予測誤差       preview(t - T) - actual(t)  … T 秒前に表示した予測が実際に当たったか
///                 (T = PrevForBackhoe.LeadTime。preview(t - T) は記録した履歴から線形補間)
///   *_norm      : 4関節の誤差の二乗和平方根 (deg)
///   physics     : 1 = 物理挙動を考慮した予測 (PrevForBackhoe.UsePhysicsPrediction), 0 = 従来方式
///   以下は PrevForBackhoe の物理挙動を考慮した予測の内部状態と学習値 (physics = 0 の行では最後の値のまま)
///   est_progress      : 実機が今いる計画上の時刻 (s)
///   measured_rate     : 実測した、計画をたどる速さ (計画の時刻 / 実時間)
///   progress_rate     : 予測に使う、計画をたどる速さ (学習値)
///   start_delay       : 計画受信から動き出すまでの遅れ (s, 学習値)
///   started           : 今回の計画で実機が動き出していれば 1
///   limiting_joint    : 予測の間に速度上限に当たるとみなした関節 (-1: なし, 0: swing, 1: boom, 2: arm, 3: bucket)
///   holding_deviation : 計画をたどり終えて (または実行されないとみなして) 止まっているので、プレビューを実機に重ねていれば 1
///   using_rate_profile: 似た計画で覚えたたどる速さを使って予測していれば 1 (0 なら ProgressRate で一定)
///   remembered_plans  : 覚えている計画の数
///   start_given_up    : 予定の発進時刻を StartGiveUpTime 過ぎても動き出さないので、計画の実行を見込むのをやめていれば 1
///   max_speed_*       : 各関節の速度上限 (deg/s, 学習値)
///   received_plan_*   : 受信した軌道計画を、受信時刻を開始時刻として再生したときの今の関節角 (deg, 予測なし)。swing は -180〜180°
///   plan_elapsed      : 計画を受信してからの経過時間 (s)。計画の長さを過ぎると received_plan_* は最後の姿勢のまま
/// </summary>
public class PreviewJointErrorLogger : MonoBehaviour
{
    [Tooltip("記録を行うか")]
    public bool Recording = true;

    [Tooltip("記録間隔 (s)。0 で毎フレーム")]
    public float SampleInterval = 0f;

    [Tooltip("予測誤差の比較時間 T (s)。0 以下なら PrevForBackhoe.LeadTime を使う")]
    public float HorizonOverride = 0f;

    [Tooltip("出力フォルダ。空ならプロジェクト直下の EvaluationLogs")]
    public string OutputDirectory = "";

    [Tooltip("ファイル名の先頭 (後ろにオブジェクト名と日時が付く)")]
    public string FilePrefix = "preview_joint_error";

    [Header("確認用 (読み取り専用) [swing, boom, arm, bucket] deg")]
    public float[] LastInstantError = new float[4];
    public float[] LastPredictError = new float[4];
    public string CurrentFilePath;

    static readonly string[] JointNames = { "swing", "boom", "arm", "bucket" };
    readonly double[] planQ = new double[4];

    JointSubscriber machineJoints;
    ModeSelector mode;
    PrevForBackhoe preview;
    StreamWriter writer;
    float sampleTimer;
    float searchTimer;
    int linesSinceFlush;

    // 予測誤差用: プレビュー関節角 (deg) の履歴
    readonly List<(float time, float[] deg)> previewHistory = new List<(float, float[])>();

    static readonly CultureInfo IC = CultureInfo.InvariantCulture;

    void Start()
    {
        machineJoints = GetComponent<JointSubscriber>();
        GameObject selector = GameObject.Find("FieldManager");
        if (selector != null) mode = selector.GetComponent<ModeSelector>();
        if (machineJoints == null) Debug.LogWarning("[PreviewJointErrorLogger] JointSubscriber が見つかりません: " + name);
    }

    // PrevForBackhoe の Update 後に値を取るため LateUpdate
    void LateUpdate()
    {
        bool active = Recording
                   && machineJoints != null
                   && mode != null
                   && mode.WhichMode == ModeSelector.ModeOption.PreviewAndPlay;
        if (!active)
        {
            CloseFile();
            return;
        }

        if (preview == null && !FindPreview()) return;

        // 実機の関節角を未受信、またはプレビューがまだ計画を表示していない間は記録しない
        if (machineJoints.LastReceivedTime < 0 || !preview.HasPreviewJoints) return;

        float now = Time.time;
        float[] actual = new float[4];
        float[] prev = new float[4];
        for (int i = 0; i < 4; i++)
        {
            actual[i] = (float)(machineJoints.JointPositions[i] * Mathf.Rad2Deg);
            prev[i] = (float)(preview.PreviewJoints[i] * Mathf.Rad2Deg);
        }
        // swing は実機・プレビューとも -180〜180° にそろえて記録する
        actual[0] = WrapDeg(actual[0]);
        prev[0] = WrapDeg(prev[0]);

        float horizon = HorizonOverride > 0f ? HorizonOverride : (float)preview.LeadTime;

        // 履歴は毎フレーム保持（補間精度のため）
        previewHistory.Add((now, prev));
        float keep = horizon + 2f;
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

        float[] instErr = Diff(prev, actual);
        Array.Copy(instErr, LastInstantError, 4);

        var cols = new List<string>
        {
            now.ToString("F4", IC),
            DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", IC),
        };
        foreach (float v in actual) cols.Add(F(v));
        foreach (float v in prev) cols.Add(F(v));
        foreach (float v in instErr) cols.Add(F(v));
        cols.Add(F(Norm(instErr)));

        if (TryGetPreviewAt(now - horizon, out float[] past))
        {
            past[0] = WrapDeg(past[0]);
            float[] predErr = Diff(past, actual);
            Array.Copy(predErr, LastPredictError, 4);
            foreach (float v in past) cols.Add(F(v));
            foreach (float v in predErr) cols.Add(F(v));
            cols.Add(F(Norm(predErr)));
        }
        else
        {
            for (int i = 0; i < 9; i++) cols.Add(""); // まだ T 秒分の履歴がない
        }

        cols.Add(F(horizon));
        cols.Add(preview.PreviewPlanTime.ToString("F4", IC));
        cols.Add((now - machineJoints.LastReceivedTime).ToString("F4", IC)); // 実機データの鮮度
        cols.Add(preview.UsingPhysicsPrediction ? "1" : "0");                // 物理挙動を考慮した予測か
        // 物理挙動を考慮した予測の内部状態と学習値
        cols.Add(F(preview.EstimatedProgress));
        cols.Add(F(preview.MeasuredProgressRate));
        cols.Add(F(preview.ProgressRate));
        cols.Add(F(preview.StartDelay));
        cols.Add(preview.Started ? "1" : "0");
        cols.Add(preview.LimitingJoint.ToString(IC));
        cols.Add(preview.HoldingDeviation ? "1" : "0");
        cols.Add(preview.StartGivenUp ? "1" : "0");
        cols.Add(preview.UsingRememberedProfile ? "1" : "0");
        cols.Add(preview.RememberedPlanCount.ToString(IC));
        for (int i = 0; i < 4; i++)
            cols.Add(preview.MaxJointSpeedDeg != null && i < preview.MaxJointSpeedDeg.Length ? F(preview.MaxJointSpeedDeg[i]) : "");

        // 受信した軌道計画 (受信時刻を開始時刻として再生)
        if (preview.TryGetReceivedPlanNow(planQ, out double planElapsed))
        {
            for (int i = 0; i < 4; i++)
            {
                float v = (float)(planQ[i] * Mathf.Rad2Deg);
                cols.Add(F(i == 0 ? WrapDeg(v) : v));
            }
            cols.Add(planElapsed.ToString("F4", IC));
        }
        else
        {
            for (int i = 0; i < 5; i++) cols.Add("");
        }

        writer.WriteLine(string.Join(",", cols));

        if (++linesSinceFlush >= 30)
        {
            writer.Flush();
            linesSinceFlush = 0;
        }
    }

    // preview - actual。swing (index 0) は ±180° に折り返す
    static float[] Diff(float[] preview, float[] actual)
    {
        var d = new float[4];
        d[0] = Mathf.DeltaAngle(actual[0], preview[0]);
        for (int i = 1; i < 4; i++) d[i] = preview[i] - actual[i];
        return d;
    }

    // 角度を -180〜180° に折り返す
    static float WrapDeg(float deg) => Mathf.DeltaAngle(0f, deg);

    static float Norm(float[] v)
    {
        float s = 0f;
        foreach (float x in v) s += x * x;
        return Mathf.Sqrt(s);
    }

    bool FindPreview()
    {
        searchTimer -= Time.deltaTime;
        if (searchTimer > 0f) return false;
        searchTimer = 0.5f;

        foreach (var p in FindObjectsOfType<PrevForBackhoe>())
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

    // 履歴から時刻 t のプレビュー関節角を線形補間で求める (swing は角度として補間)
    bool TryGetPreviewAt(float t, out float[] deg)
    {
        deg = null;
        if (previewHistory.Count < 2 || t < previewHistory[0].time) return false;

        for (int i = previewHistory.Count - 1; i > 0; i--)
        {
            var a = previewHistory[i - 1];
            var b = previewHistory[i];
            if (a.time <= t && t <= b.time)
            {
                float dt = b.time - a.time;
                float r = dt > 1e-6f ? (t - a.time) / dt : 1f;
                deg = new float[4];
                deg[0] = Mathf.LerpAngle(a.deg[0], b.deg[0], r);
                for (int j = 1; j < 4; j++) deg[j] = Mathf.Lerp(a.deg[j], b.deg[j], r);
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

        var header = new List<string> { "time", "utc" };
        foreach (string j in JointNames) header.Add("actual_" + j);
        foreach (string j in JointNames) header.Add("preview_" + j);
        foreach (string j in JointNames) header.Add("inst_err_" + j);
        header.Add("inst_err_norm");
        foreach (string j in JointNames) header.Add("past_preview_" + j);
        foreach (string j in JointNames) header.Add("pred_err_" + j);
        header.Add("pred_err_norm");
        header.Add("horizon");
        header.Add("plan_time");
        header.Add("actual_age");
        header.Add("physics");
        header.Add("est_progress");
        header.Add("measured_rate");
        header.Add("progress_rate");
        header.Add("start_delay");
        header.Add("started");
        header.Add("limiting_joint");
        header.Add("holding_deviation");
        header.Add("start_given_up");
        header.Add("using_rate_profile");
        header.Add("remembered_plans");
        foreach (string j in JointNames) header.Add("max_speed_" + j);
        foreach (string j in JointNames) header.Add("received_plan_" + j);
        header.Add("plan_elapsed");
        writer.WriteLine(string.Join(",", header));

        linesSinceFlush = 0;
        sampleTimer = 0f;
        Debug.Log("[PreviewJointErrorLogger] 記録開始: " + CurrentFilePath);
    }

    void CloseFile()
    {
        if (writer == null) return;
        writer.Flush();
        writer.Close();
        writer = null;
        preview = null; // モード切替でプレビューは破棄されるので次回探し直す
        previewHistory.Clear();
        Debug.Log("[PreviewJointErrorLogger] 記録終了: " + CurrentFilePath);
    }

    void OnDisable() => CloseFile();
    void OnApplicationQuit() => CloseFile();

    static string F(float v) => v.ToString("F4", IC);
}
