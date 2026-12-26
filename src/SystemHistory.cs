using System;
using System.Collections.Generic;
namespace CodexUsageMeter
{
    internal sealed class SystemHistoryMetric
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Unit { get; set; }
        // Where samples keep its value, and how that is read; NaN could not be measured.
        internal int Index;
        internal Func<SystemSnapshot, double> Read;
    }
    // The metrics of one set of devices by key. All samples of these devices share it.
    internal sealed class SystemHistoryMetrics : Dictionary<string, SystemHistoryMetric>
    {
        private readonly SystemSnapshot _devices = new SystemSnapshot();
        // Only readings that change while the PC is on; total capacities are shown as text beside the usage. A failed sample has none.
        internal SystemHistoryMetrics(SystemSnapshot snapshot)
        {
            if (snapshot == null) return;
            Metric("cpu", "CPU 사용률", "%", s => s.CpuAvailable ? s.CpuPercent : Double.NaN);
            Metric("memory", "메모리 사용률", "%", s => s.MemoryAvailable ? s.MemoryPercent : Double.NaN);
            Metric("memory:used", "메모리 사용량", "GB", s => s.MemoryAvailable ? s.MemoryUsedGb : Double.NaN);
            for (int index = 0; index < snapshot.Gpus.Count; index++)
            {
                int n = index;
                GpuSnapshot g = snapshot.Gpus[n];
                _devices.Gpus.Add(new GpuSnapshot { Key = g.Key, Index = g.Index, Name = g.Name });
                Metric("gpu:" + g.Key, "GPU " + g.Index + " · " + g.Name + " 사용률", "%", s => s.Gpus[n].Available ? s.Gpus[n].Percent : Double.NaN);
            }
            for (int index = 0; index < snapshot.Disks.Count; index++)
            {
                int n = index;
                DiskSnapshot d = snapshot.Disks[n];
                _devices.Disks.Add(new DiskSnapshot { Key = d.Key, Name = d.Name });
                Metric("disk:" + d.Key, d.Name + " 사용률", "%", s => s.Disks[n].Available ? s.Disks[n].Percent : Double.NaN);
                Metric("disk:" + d.Key + ":read", d.Name + " 읽기", "B/s", s => s.Disks[n].Available ? s.Disks[n].ReadBytesPerSecond : Double.NaN);
                Metric("disk:" + d.Key + ":write", d.Name + " 쓰기", "B/s", s => s.Disks[n].Available ? s.Disks[n].WriteBytesPerSecond : Double.NaN);
            }
            for (int index = 0; index < snapshot.Networks.Count; index++)
            {
                int n = index;
                NetworkSnapshot a = snapshot.Networks[n];
                _devices.Networks.Add(new NetworkSnapshot { Key = a.Key, Name = a.Name });
                Metric("network:" + a.Key, a.Name + " 네트워크 사용률", "%", s => s.Networks[n].RatesAvailable && s.Networks[n].LinkSpeedBitsPerSecond > 0 ? s.Networks[n].Percent : Double.NaN);
                Metric("network:" + a.Key + ":receive", a.Name + " 수신", "B/s", s => s.Networks[n].RatesAvailable ? s.Networks[n].ReceiveBytesPerSecond : Double.NaN);
                Metric("network:" + a.Key + ":send", a.Name + " 송신", "B/s", s => s.Networks[n].RatesAvailable ? s.Networks[n].SendBytesPerSecond : Double.NaN);
            }
        }
        private void Metric(string key, string label, string unit, Func<SystemSnapshot, double> read)
        {
            SystemHistoryMetric same;
            this[key] = new SystemHistoryMetric { Key = key, Label = label, Unit = unit, Read = read, Index = TryGetValue(key, out same) ? same.Index : Count };
        }
        // Whether the snapshot has the same devices in the same order, so that these metrics describe it.
        internal bool Describe(SystemSnapshot snapshot)
        {
            if (Count == 0 || _devices.Gpus.Count != snapshot.Gpus.Count || _devices.Disks.Count != snapshot.Disks.Count || _devices.Networks.Count != snapshot.Networks.Count) return false;
            for (int n = 0; n < snapshot.Gpus.Count; n++)
                if (_devices.Gpus[n].Key != snapshot.Gpus[n].Key || _devices.Gpus[n].Index != snapshot.Gpus[n].Index || _devices.Gpus[n].Name != snapshot.Gpus[n].Name) return false;
            for (int n = 0; n < snapshot.Disks.Count; n++)
                if (_devices.Disks[n].Key != snapshot.Disks[n].Key || _devices.Disks[n].Name != snapshot.Disks[n].Name) return false;
            for (int n = 0; n < snapshot.Networks.Count; n++)
                if (_devices.Networks[n].Key != snapshot.Networks[n].Key || _devices.Networks[n].Name != snapshot.Networks[n].Name) return false;
            return true;
        }
    }
    // The values of one sample by metric key; null could not be measured or is not kept.
    internal struct SystemHistoryValues
    {
        private readonly SystemHistoryMetrics _metrics;
        private readonly double[] _numbers;
        internal SystemHistoryValues(SystemHistoryMetrics metrics, double[] numbers) { _metrics = metrics; _numbers = numbers; }
        internal int Count { get { return _numbers.Length; } }
        internal double? this[string key]
        {
            get
            {
                SystemHistoryMetric metric;
                return _metrics.TryGetValue(key, out metric) && !Double.IsNaN(_numbers[metric.Index]) ? (double?)_numbers[metric.Index] : null;
            }
        }
    }
    internal sealed class SystemHistorySample
    {
        private static readonly SystemHistoryMetrics None = new SystemHistoryMetrics(null);
        private readonly double[] _numbers;
        public DateTime Time { get; private set; }
        internal SystemHistoryMetrics Metrics { get; private set; }
        internal SystemHistoryValues Values { get { return new SystemHistoryValues(Metrics, _numbers); } }
        internal SystemHistorySample(DateTime time, SystemSnapshot snapshot)
        {
            if (snapshot != null && (snapshot.Metrics == null || !snapshot.Metrics.Describe(snapshot))) snapshot.Metrics = new SystemHistoryMetrics(snapshot);
            Time = time; Metrics = snapshot == null ? None : snapshot.Metrics;
            _numbers = new double[Metrics.Count];
            foreach (SystemHistoryMetric metric in Metrics.Values)
            {
                double value = metric.Read(snapshot);
                _numbers[metric.Index] = Double.IsInfinity(value) ? Double.NaN : value;
            }
        }
        // Null when the history does not keep this metric.
        internal SystemHistoryMetric Metric(string key)
        {
            SystemHistoryMetric metric;
            return Metrics.TryGetValue(key, out metric) ? metric : null;
        }
    }
    internal sealed class SystemHistory
    {
        private readonly List<SystemHistorySample> _samples = new List<SystemHistorySample>();
        internal List<SystemHistorySample> Read(DateTime now)
        {
            Expire(now);
            return new List<SystemHistorySample>(_samples);
        }
        private void Expire(DateTime now) { _samples.RemoveAll(s => s.Time < now.AddMinutes(-30)); }
        internal void Add(DateTime time, SystemSnapshot snapshot)
        {
            Expire(time);
            if (snapshot != null)
            {
                // Also devices that come and go repeat the metrics of an earlier sample.
                SystemHistorySample known = _samples.FindLast(s => s.Metrics.Describe(snapshot));
                if (known != null) snapshot.Metrics = known.Metrics;
            }
            _samples.Add(Sample(time, snapshot));
            if (_samples.Count > 1801) _samples.RemoveRange(0, _samples.Count - 1801);
        }
        internal static SystemHistorySample Sample(DateTime time, SystemSnapshot snapshot) { return new SystemHistorySample(time, snapshot); }
    }
}
