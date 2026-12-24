using System;
using System.Collections.Generic;
using System.Linq;

namespace Mknk.LaptopFanChecker
{
    public static class FanTestEvaluator
    {
        public static EvaluationResult Evaluate(
            IList<TelemetrySample> samples,
            double safetyCutoffC,
            bool airflowIncreaseConfirmed,
            bool abnormalNoise,
            TestPhase finalPhase)
        {
            List<TelemetrySample> load = samples.Where(s => s.Phase == TestPhase.Load).ToList();
            double? loadEnd = Median(LastValues(load, s => s.TemperatureC, 5));
            EvaluationResult result = Measure(samples, load, loadEnd);
            result.SafetyCutoffC = safetyCutoffC;
            result.CompletedAllPhases = finalPhase == TestPhase.Complete;

            if (finalPhase == TestPhase.SensorChanged)
            {
                SetUnknown(result, "検査停止：温度の取得元が変わりました",
                    "CPU直結温度とACPI温度が切り替わったため、温度差を比較できません。");
                result.RecommendedAction = "温度の取得元が安定してから、最初から再検査してください。";
                return result;
            }

            if (finalPhase == TestPhase.TemperatureIncomplete)
            {
                SetUnknown(result, "検査停止：CPU温度の一部を取得できません",
                    "すべてのCPUの温度を確認できなくなったため、負荷を停止しました。");
                result.RecommendedAction = "センサーを再検出し、すべてのCPUの温度が安定してから再検査してください。";
                return result;
            }

            if (finalPhase == TestPhase.SensorLost)
            {
                SetUnknown(result, "検査停止：温度センサーを取得できません", "安全にCPU温度を監視できなくなったため、負荷を停止しました。");
                result.RecommendedAction = "センサー接続を再検出し、CPU温度を確認してから再検査してください。";
                return result;
            }

            if (finalPhase == TestPhase.SamplingInterrupted)
            {
                SetUnknown(result, "検査停止：温度測定が途切れました",
                    "温度を連続して確認できなかったため、検査を停止しました。");
                result.RecommendedAction = "スリープや他の処理による遅延がない状態で、最初から再検査してください。";
                return result;
            }

            if (finalPhase == TestPhase.Aborted)
            {
                SetUnknown(result, "テスト中断", "使用者がテストを途中で停止したため、判定に必要な全工程がありません。");
                result.RecommendedAction = "吸気・排気口を確認し、標準テストを最初から実行してください。";
                return result;
            }

            if (result.MaximumTemperatureC.HasValue && (finalPhase == TestPhase.SafetyStop || result.MaximumTemperatureC >= safetyCutoffC))
            {
                result.Level = VerdictLevel.Suspect;
                result.Verdict = "要点検：高温保護停止";
                result.Basis = String.Format("CPU温度が保護停止値 {0:0}℃ に到達しました（最高 {1:0.0}℃）。", safetyCutoffC, result.MaximumTemperatureC);
                result.Limitation = "設定した保護値による停止であり、故障を確定するものではありません。CPU固有のTjMaxやメーカー仕様を確認してください。";
                result.RecommendedAction = "冷却後に、ファン接続・埃詰まり・ヒートシンク密着・グリス・排気を点検してください。";
                return result;
            }

            if (load.Count < 5 || !loadEnd.HasValue)
            {
                SetUnknown(result, "判定不能", "CPU温度または負荷工程のデータが不足しています。");
                result.RecommendedAction = "管理者として再起動し、センサー一覧でCPU温度が取得できることを確認してください。";
                return result;
            }

            if (abnormalNoise)
            {
                result.Level = VerdictLevel.Suspect;
                result.Verdict = "要点検：ファン異音";
                result.Basis = "負荷中の擦れ音・唸り・周期音が記録されています。回転していても軸受や羽根の異常はあり得ます。";
                result.Limitation = "異音の種類や発生部位はソフトウェアだけでは特定できません。";
                result.RecommendedAction = "電源を切り、羽根への接触、ケーブル、軸ぶれ、固定ねじを目視点検してください。";
                return result;
            }

            double baseline = result.BaselineTemperatureC ?? load.First(s => s.TemperatureC.HasValue).TemperatureC.Value;
            if (result.DirectRpmAssessment && result.MaximumFanRpm == 0 && result.MaximumTemperatureC >= 80.0)
                return ReportNoRotation(result, baseline);
            if (HasInsufficientCooling(result, loadEnd.Value))
                return ReportInsufficientCooling(result);
            if (HoldForPowerConditions(load, result)) return result;

            bool sustainedHeat = loadEnd.Value >= baseline + 4.0 &&
                load.Max(s => s.TemperatureC) - loadEnd.Value < 4.0;
            return result.DirectRpmAssessment
                ? AssessFan(result, sustainedHeat)
                : AssessCooling(result, sustainedHeat, airflowIncreaseConfirmed);
        }

        private static EvaluationResult Measure(IList<TelemetrySample> samples, List<TelemetrySample> load, double? loadEnd)
        {
            EvaluationResult result = new EvaluationResult();
            List<TelemetrySample> idle = samples.Where(s => s.Phase == TestPhase.Idle).ToList();
            List<TelemetrySample> cool = samples.Where(s => s.Phase == TestPhase.Cooldown).ToList();

            result.BaselineTemperatureC = Median(LastValues(idle, s => s.TemperatureC, 10));
            result.MaximumTemperatureC = samples.Max(s => s.TemperatureC);
            // A boost peak can subside well before stress stops. Count only the subsequent cooling.
            result.CooldownEndTemperatureC = Median(LastValues(cool, s => s.TemperatureC, 10));
            result.CooldownDropC = loadEnd - result.CooldownEndTemperatureC;

            result.DirectRpmAssessment = load.Count >= 5 && load.All(s => s.FanSensorAvailable && s.FanRpm >= 0) &&
                samples.Where(s => s.FanSensorAvailable).Select(s => s.FanSensorName).Distinct().Count() <= 1;
            result.BaselineFanRpm = Median(LastValues(idle, s => s.FanRpm, 10));
            result.MaximumFanRpm = load.Max(s => s.FanRpm);
            result.FanIncreaseRpm = result.MaximumFanRpm - result.BaselineFanRpm;
            result.LoadEndTemperatureSlopePerSecond = EndSlope(load, 20);
            return result;
        }

        private static EvaluationResult ReportNoRotation(EvaluationResult result, double baseline)
        {
            double maxTemp = result.MaximumTemperatureC.Value;
            result.Level = VerdictLevel.Suspect;
            result.Verdict = "異常疑い：負荷中の回転を確認できず";
            result.Basis = String.Format(
                "CPU温度が最高 {0:0.0}℃（待機時比 +{1:0.0}℃）まで上昇しましたが、有効なファン回転を検出できませんでした。",
                maxTemp, maxTemp - baseline);
            result.Limitation = "ECやBIOSがRPMを正しく公開しない機種では、実際に回転していても0 RPMと表示されることがあります。";
            result.RecommendedAction = "排気の風と作動音を確認し、BIOS診断またはメーカー診断も併用してください。";
            return result;
        }

        private static bool HasInsufficientCooling(EvaluationResult result, double loadEnd)
        {
            double maxTemp = result.MaximumTemperatureC.Value;
            double nearCutoff = result.SafetyCutoffC - 3.0;
            // Acceleration alone cannot rule out persistent heat. An early peak can resolve under load.
            if (maxTemp >= nearCutoff && maxTemp - (result.CooldownEndTemperatureC ?? maxTemp) < 2.0)
                return true;
            if (loadEnd >= nearCutoff && (result.CooldownDropC ?? 0.0) < 2.0)
                return true;
            return !result.DirectRpmAssessment && maxTemp > 88.0 && result.LoadEndTemperatureSlopePerSecond > 0.18;
        }

        private static EvaluationResult ReportInsufficientCooling(EvaluationResult result)
        {
            result.Level = VerdictLevel.Suspect;
            result.Verdict = result.DirectRpmAssessment ? "要点検：冷却不足の疑い" : "要点検：冷却不足の疑い（間接判定）";
            string evidence = result.DirectRpmAssessment
                ? String.Format("ファン最大 {0:0} RPM", result.MaximumFanRpm)
                : String.Format("RPM未特定、負荷終盤 {0:+0.00;-0.00;0.00}℃/秒", result.LoadEndTemperatureSlopePerSecond);
            result.Basis = String.Format("{0}。最高 {1:0.0}℃、冷却工程での変化は{2}です。",
                evidence, result.MaximumTemperatureC, result.CooldownChangeText);
            result.Limitation = "ファン停止そのものを直接確認した結果ではありません。ヒートシンクや吸排気の問題も同じ挙動になります。";
            result.RecommendedAction = "排気と作動音を確認後、埃詰まり・グリス・ヒートシンク密着・ファン接続を点検してください。";
            return result;
        }

        private static EvaluationResult AssessFan(EvaluationResult result, bool sustainedHeat)
        {
            double maxTemp = result.MaximumTemperatureC.Value;
            double maxFan = result.MaximumFanRpm.Value;
            double coolDrop = result.CooldownDropC ?? 0.0;
            bool rotating = maxFan > 0.0;
            // Only a measured baseline (including 0 RPM) establishes acceleration.
            bool responded = maxFan >= 500.0 && result.FanIncreaseRpm >= 200.0;
            bool stabilized = sustainedHeat && result.LoadEndTemperatureSlopePerSecond <= 0.12 &&
                maxTemp <= result.SafetyCutoffC - 3.0;

            if (rotating && (responded || coolDrop >= 3.0 || stabilized))
            {
                result.Level = VerdictLevel.Normal;
                result.Verdict = "正常傾向：回転数を直接確認";
                string change = result.FanIncreaseRpm.HasValue
                    ? String.Format("待機時から {0:+0;-0;0} RPM", result.FanIncreaseRpm)
                    : "待機時の回転数は未取得";
                result.Basis = String.Format(
                    "負荷中に最大 {0:0} RPM を検出（{1}）。冷却工程での変化は{2}です。",
                    maxFan, change, result.CooldownChangeText);
                result.Limitation = "単回テストです。断続故障、異音、長時間負荷時の性能までは保証しません。";
                result.RecommendedAction = "検査記録を保存し、異音がなければ通常のPC再生工程へ進めます。";
                return result;
            }

            result.Level = VerdictLevel.Caution;
            result.Verdict = "再確認推奨：回転応答が小さい";
            result.Basis = String.Format(
                "最大 {0:0} RPM、冷却工程での変化は{1}です。回転と冷却の応答を十分に確認できませんでした。",
                maxFan, result.CooldownChangeText);
            result.Limitation = "静音停止、ファンレス、水冷、低負荷、すでに高回転だった場合にも同じ結果になります。冷却構成を確認してください。";
            result.RecommendedAction = "精密テストを実行し、排気の変化とメーカー診断を照合してください。";
            return result;
        }

        private static EvaluationResult AssessCooling(EvaluationResult result, bool sustainedHeat, bool airflowIncreaseConfirmed)
        {
            double maxTemp = result.MaximumTemperatureC.Value;
            double coolDrop = result.CooldownDropC ?? 0.0;
            double slope = result.LoadEndTemperatureSlopePerSecond ?? 0.0;
            bool indirectCooling = coolDrop >= 4.0;
            bool indirectStable = sustainedHeat && result.LoadEndTemperatureSlopePerSecond <= 0.08 && maxTemp < 88.0;
            bool manualSupport = airflowIncreaseConfirmed && coolDrop >= 2.0;

            if (indirectCooling || indirectStable || manualSupport)
            {
                result.Level = VerdictLevel.Normal;
                result.Verdict = airflowIncreaseConfirmed
                    ? "正常傾向：冷却挙動＋排気確認（間接判定）"
                    : "正常傾向：冷却挙動を確認（間接判定）";
                result.Basis = String.Format(
                    "RPM未特定。最高 {0:0.0}℃、負荷終盤 {1:+0.00;-0.00;0.00}℃/秒、冷却工程での変化は{2}です。",
                    maxTemp, slope, result.CooldownChangeText);
                result.Limitation = "温度挙動からの推定であり、ファン回転・軸受・異音を直接証明するものではありません。";
                result.RecommendedAction = "排気が増えることと異音がないことを人が確認し、レポートに残してください。";
                return result;
            }

            result.Level = VerdictLevel.Caution;
            result.Verdict = "判定保留：RPM未特定・温度差不足";
            result.Basis = String.Format(
                "RPM未特定。冷却工程での変化は{0}です。短い測定では正常・異常を分けられません。",
                result.CooldownChangeText);
            result.Limitation = "EC・BIOS・マザーボードがCPUファンのRPMを公開しない構成では、ソフトウェアだけでは限界があります。";
            result.RecommendedAction = "精密テストを行い、排気・作動音・BIOS診断を併用してください。";
            return result;
        }

        private static bool HoldForPowerConditions(List<TelemetrySample> load, EvaluationResult result)
        {
            string reason = PowerMetrics.FindRestriction(load);
            if (reason == null) return false;
            result.Level = VerdictLevel.Caution;
            result.Verdict = "判定保留：電力制限の可能性";
            result.Basis = reason;
            if (result.DirectRpmAssessment)
                result.Basis += String.Format(" ファン最大 {0:0} RPM。", result.MaximumFanRpm);
            result.Limitation = "発熱量が減ると温度も下がるため、冷却性能は判定できません。";
            result.RecommendedAction = "AC接続と電源モードを確認し、同じ負荷で再検査してください。";
            return true;
        }

        private static void SetUnknown(EvaluationResult result, string verdict, string basis)
        {
            result.Level = VerdictLevel.Unknown;
            result.Verdict = verdict;
            result.Basis = basis;
            result.Limitation = "判定に必要な測定条件がそろっていません。";
        }

        private static IEnumerable<double> LastValues(
            IEnumerable<TelemetrySample> source,
            Func<TelemetrySample, double?> selector,
            int count)
        {
            return source.Where(s => selector(s).HasValue)
                .OrderByDescending(s => s.ElapsedSeconds)
                .Take(count)
                .Select(s => selector(s).Value);
        }

        private static double? Median(IEnumerable<double> source)
        {
            List<double> values = source.OrderBy(v => v).ToList();
            if (values.Count == 0)
                return null;
            int middle = values.Count / 2;
            if ((values.Count % 2) == 1)
                return values[middle];
            return (values[middle - 1] + values[middle]) / 2.0;
        }

        private static double? EndSlope(IList<TelemetrySample> source, int maxPoints)
        {
            List<TelemetrySample> values = source.Where(s => s.TemperatureC.HasValue)
                .OrderByDescending(s => s.ElapsedSeconds)
                .Take(maxPoints)
                .OrderBy(s => s.ElapsedSeconds)
                .ToList();
            if (values.Count < 3)
                return null;

            double meanX = values.Average(s => s.ElapsedSeconds);
            double meanY = values.Average(s => s.TemperatureC.Value);
            double numerator = 0.0;
            double denominator = 0.0;
            foreach (TelemetrySample sample in values)
            {
                double dx = sample.ElapsedSeconds - meanX;
                numerator += dx * (sample.TemperatureC.Value - meanY);
                denominator += dx * dx;
            }
            if (denominator < 0.0001)
                return null;
            return numerator / denominator;
        }
    }
}
