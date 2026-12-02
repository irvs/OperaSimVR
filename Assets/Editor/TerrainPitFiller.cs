using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// Terrain の微小な穴（周囲より局所的に凹んだ高さサンプル）を周囲の中央値で埋めるエディタツール。
// 点群から作った地形で、点が欠けた箇所が針状の穴になるのを除去する。
// Terrain の Hole（Paint Holes で開けた穴）もあわせて塞げる。
//
// 使い方: メニュー Tools > Terrain > Fill Small Pits
// バッチ: Unity.exe -batchmode -quit -projectPath <proj> -executeMethod TerrainPitFiller.BatchRun
//         -terrainAsset Assets/Terrains/xxx.asset [-apply] [-thresholdM 0.2] [-radius 2] [-passes 5]
public class TerrainPitFiller : EditorWindow
{
    TerrainData terrainData;
    float thresholdM = 0.2f;
    int radius = 2;
    int maxPasses = 5;
    bool fillTerrainHoles = true;
    string lastReport = "";

    [MenuItem("Tools/Terrain/Fill Small Pits")]
    static void Open()
    {
        var w = GetWindow<TerrainPitFiller>("Fill Small Pits");
        Terrain t = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponent<Terrain>() : null;
        if (t == null) t = Terrain.activeTerrain;
        if (t != null) w.terrainData = t.terrainData;
    }

    void OnGUI()
    {
        terrainData = (TerrainData)EditorGUILayout.ObjectField("TerrainData", terrainData, typeof(TerrainData), false);
        thresholdM = EditorGUILayout.FloatField(new GUIContent("しきい値 (m)", "周囲の中央値よりこれ以上低いサンプルを穴とみなす"), thresholdM);
        radius = EditorGUILayout.IntSlider(new GUIContent("探索半径 (サンプル)", "この半径の窓の中央値で埋める。穴の幅の半分より大きくする"), radius, 1, 8);
        maxPasses = EditorGUILayout.IntSlider("最大反復回数", maxPasses, 1, 20);
        fillTerrainHoles = EditorGUILayout.Toggle("Terrain Hole も塞ぐ", fillTerrainHoles);

        if (terrainData != null)
        {
            float cell = terrainData.size.x / (terrainData.heightmapResolution - 1);
            EditorGUILayout.HelpBox($"解像度 {terrainData.heightmapResolution}, 1サンプル ≈ {cell:F3} m, 窓幅 ≈ {cell * (2 * radius + 1):F2} m", MessageType.None);
        }

        using (new EditorGUI.DisabledScope(terrainData == null))
        {
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("解析のみ")) lastReport = Run(terrainData, thresholdM, radius, maxPasses, fillTerrainHoles, false);
            if (GUILayout.Button("穴を埋める")) lastReport = Run(terrainData, thresholdM, radius, maxPasses, fillTerrainHoles, true);
            EditorGUILayout.EndHorizontal();
        }
        if (!string.IsNullOrEmpty(lastReport)) EditorGUILayout.HelpBox(lastReport, MessageType.Info);
    }

    public static string Run(TerrainData td, float thresholdM, int radius, int maxPasses, bool fillTerrainHoles, bool apply)
    {
        int res = td.heightmapResolution;
        float[,] h = td.GetHeights(0, 0, res, res);
        float thr = thresholdM / td.size.y; // 正規化高さでのしきい値

        int totalFixed = 0;
        float maxDepth = 0f;
        var changedCells = new HashSet<int>();
        int passesUsed = 0;

        for (int pass = 0; pass < maxPasses; pass++)
        {
            passesUsed = pass + 1;
            int fixedThisPass = FillPass(h, res, radius, thr, ref maxDepth, changedCells);
            totalFixed += fixedThisPass;
            if (fixedThisPass == 0) break;
            EditorUtility.DisplayProgressBar("Fill Small Pits", $"pass {pass + 1}: {fixedThisPass} samples", (pass + 1f) / maxPasses);
        }
        EditorUtility.ClearProgressBar();

        // Terrain Hole（false = 穴）
        int holeRes = td.holesResolution;
        bool[,] holes = td.GetHoles(0, 0, holeRes, holeRes);
        int holeCount = 0;
        for (int y = 0; y < holeRes; y++)
            for (int x = 0; x < holeRes; x++)
                if (!holes[y, x]) { holeCount++; holes[y, x] = true; }

        string report =
            $"{td.name}: 解像度 {res}, 高さスケール {td.size.y} m\n" +
            $"凹み補正: {changedCells.Count} サンプル (延べ {totalFixed}, {passesUsed} pass), 最大深さ {maxDepth * td.size.y:F3} m\n" +
            $"Terrain Hole: {holeCount} セル" + (fillTerrainHoles ? "" : "（塞がない設定）");

        if (apply)
        {
            Undo.RegisterCompleteObjectUndo(td, "Fill Small Pits");
            if (changedCells.Count > 0) td.SetHeights(0, 0, h);
            if (fillTerrainHoles && holeCount > 0) td.SetHoles(0, 0, holes);
            EditorUtility.SetDirty(td);
            AssetDatabase.SaveAssets();
            report += "\n→ 適用して保存しました";
        }
        else
        {
            report += "\n（解析のみ。変更していません）";
        }
        Debug.Log("[TerrainPitFiller] " + report);
        return report;
    }

    // 1パス: 窓平均で候補を絞り、窓中央値より thr 以上低いサンプルを中央値に置き換える
    static int FillPass(float[,] h, int res, int r, float thr, ref float maxDepth, HashSet<int> changed)
    {
        // 積分画像
        var integral = new double[res + 1, res + 1];
        for (int y = 0; y < res; y++)
        {
            double row = 0;
            for (int x = 0; x < res; x++)
            {
                row += h[y, x];
                integral[y + 1, x + 1] = integral[y, x + 1] + row;
            }
        }

        var src = (float[,])h.Clone();
        var window = new List<float>((2 * r + 1) * (2 * r + 1));
        int count = 0;

        for (int y = 0; y < res; y++)
        {
            int y0 = Math.Max(0, y - r), y1 = Math.Min(res - 1, y + r);
            for (int x = 0; x < res; x++)
            {
                int x0 = Math.Max(0, x - r), x1 = Math.Min(res - 1, x + r);
                int n = (y1 - y0 + 1) * (x1 - x0 + 1);
                double sum = integral[y1 + 1, x1 + 1] - integral[y0, x1 + 1] - integral[y1 + 1, x0] + integral[y0, x0];
                float v = src[y, x];
                if ((float)(sum / n) - v <= thr) continue; // 平均より十分低くなければ穴ではない

                window.Clear();
                for (int yy = y0; yy <= y1; yy++)
                    for (int xx = x0; xx <= x1; xx++)
                        window.Add(src[yy, xx]);
                window.Sort();
                float median = window[window.Count / 2];

                float depth = median - v;
                if (depth > thr)
                {
                    h[y, x] = median;
                    if (depth > maxDepth) maxDepth = depth;
                    changed.Add(y * res + x);
                    count++;
                }
            }
        }
        return count;
    }

    // ---- バッチ実行 ----
    public static void BatchRun()
    {
        string[] args = Environment.GetCommandLineArgs();
        string path = GetArg(args, "-terrainAsset", "Assets/Terrains/PWRI-DXField.asset");
        bool apply = Array.IndexOf(args, "-apply") >= 0;
        float thr = float.Parse(GetArg(args, "-thresholdM", "0.2"), System.Globalization.CultureInfo.InvariantCulture);
        int radius = int.Parse(GetArg(args, "-radius", "2"));
        int passes = int.Parse(GetArg(args, "-passes", "5"));

        var td = AssetDatabase.LoadAssetAtPath<TerrainData>(path);
        if (td == null) { Debug.LogError("[TerrainPitFiller] TerrainData not found: " + path); EditorApplication.Exit(1); return; }
        Run(td, thr, radius, passes, true, apply);
    }

    static string GetArg(string[] args, string name, string def)
    {
        int i = Array.IndexOf(args, name);
        return (i >= 0 && i + 1 < args.Length) ? args[i + 1] : def;
    }
}
