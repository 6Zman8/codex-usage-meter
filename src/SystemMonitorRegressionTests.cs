using System;
using System.Collections.Generic;
using System.Linq;

namespace CodexUsageMeter
{
    internal static class SystemMonitorRegressionTests
    {
        private const string SmallAdapter = "_luid_0x00000000_0x0000A001_phys_0", BigAdapter = "_luid_0x00000000_0x0000B002_phys_0";

        private static void Require(bool condition, string message) { if (!condition) throw new Exception("PC sensors: " + message); }

        // Counter objects as Windows would list them; an object that is not here fails like a counter that does not exist.
        private sealed class FakeCounters
        {
            internal readonly Dictionary<string, List<CounterRow>> Objects = new Dictionary<string, List<CounterRow>>();

            internal List<CounterRow> Read(bool rates, string objectName, params string[] counterNames)
            {
                List<CounterRow> rows;
                if (!Objects.TryGetValue(objectName, out rows)) throw new InvalidOperationException(objectName);
                Require(rates == (objectName != "GPU Adapter Memory") && rows.All(row => row.Values.Length == counterNames.Length), "requested counters of " + objectName);
                return rows;
            }

            internal void Set(string objectName, params CounterRow[] rows) { Objects[objectName] = rows.ToList(); }

            internal SystemMonitor Monitor(params string[] gpuNames)
            {
                return new SystemMonitor(Read, new Dictionary<int, SystemMonitor.DiskDescriptor> { { 0, new SystemMonitor.DiskDescriptor { Media = "SSD", Model = "Fixture", Size = 1000000000000 } } },
                    gpuNames.Select(name => new SystemMonitor.GpuDescriptor { Name = name }).ToList());
            }
        }

        private static CounterRow Row(string name, params long?[] values) { return new CounterRow { Name = name, Values = values }; }
        private static CounterRow Engine(int process, string adapter, int engine, long? percent)
        {
            return Row("pid_" + process + adapter + "_eng_" + engine + "_engtype_3D", percent);
        }
        private static SystemSnapshot Sample(SystemMonitor monitor) { return monitor.SampleAsync().GetAwaiter().GetResult(); }

        internal static void Run(Action<string> log)
        {
            VerifyGpus();
            VerifyFailures();
            VerifyDisks();
            VerifyWindowsCounters();
            log("PASS PC sensors: GPU adapters, engines and values above 100, missing counters with recovery, disks added and removed, first Windows reading");
        }

        private static void VerifyGpus()
        {
            var counters = new FakeCounters();
            counters.Set("PhysicalDisk");
            counters.Set("GPU Adapter Memory", Row(SmallAdapter.Substring(1), 10), Row(BigAdapter.Substring(1), 5000000000));
            counters.Set("GPU Engine", Engine(1, SmallAdapter, 0, 30), Engine(2, SmallAdapter, 0, 25), Engine(2, SmallAdapter.ToLowerInvariant(), 1, 40),
                Engine(1, BigAdapter, 0, 7), Engine(1, BigAdapter, 1, 9), Engine(3, BigAdapter, 1, null), Row("unknown", 99));
            SystemMonitor monitor = counters.Monitor("First", "Second");
            SystemSnapshot sample = Sample(monitor);
            Require(sample.Gpus.Select(gpu => gpu.Index + gpu.Name + gpu.Key).SequenceEqual(new[] { "0Firstgpu:" + BigAdapter, "1Secondgpu:" + SmallAdapter }), "adapters follow their memory");
            Require(sample.Gpus[0].Percent == 9 && sample.Gpus[1].Percent == 55 && sample.GpuPercent == 55, "busiest engine summed over processes");
            Require(sample.GpuAvailable && sample.Gpus.All(gpu => gpu.Available), "a new process does not hide its adapter");
            Require(!sample.DiskAvailable && sample.Disks.Count == 0 && sample.Warning == null, "no disk is not a failure");

            counters.Set("GPU Engine", Engine(1, SmallAdapter, 0, 70), Engine(2, SmallAdapter, 0, 60), Engine(1, BigAdapter, 0, 1588));
            sample = Sample(monitor);
            Require(sample.Gpus.All(gpu => gpu.Percent == 100) && sample.GpuPercent == 100, "GPU above 100");

            // Without memory readings the adapter with more instances comes first.
            counters.Objects.Remove("GPU Adapter Memory");
            sample = Sample(monitor);
            Require(sample.Gpus[0].Key == "gpu:" + SmallAdapter && sample.Warning == null, "adapter order without memory readings");

            // The second adapter leaves, then comes back before it has two samples.
            counters.Set("GPU Engine", Engine(1, SmallAdapter, 0, 12));
            sample = Sample(monitor);
            Require(sample.Gpus[0].Available && sample.Gpus[0].Percent == 12 && sample.Gpus[1].Key == "gpu:controller:1" && !sample.Gpus[1].Available, "removed adapter");
            counters.Set("GPU Engine", Engine(1, SmallAdapter, 0, 12), Engine(2, SmallAdapter, 0, 1), Engine(1, BigAdapter, 0, null));
            sample = Sample(monitor);
            Require(sample.Gpus[1].Key == "gpu:" + BigAdapter && !sample.Gpus[1].Available, "an unmeasured adapter is not a real 0%");
        }

        private static void VerifyFailures()
        {
            var counters = new FakeCounters();
            SystemMonitor monitor = counters.Monitor("Only");
            SystemSnapshot sample = Sample(monitor);
            Require(sample.Warning == "디스크, GPU 센서를 읽지 못했습니다." && !sample.DiskAvailable && !sample.GpuAvailable && sample.Disks.Count == 0 && sample.Gpus.Count == 0, "all counters missing");
            Require(sample.CpuAvailable && sample.MemoryAvailable, "other sensors keep working");
            counters.Set("PhysicalDisk", Row("0 C:", 5, 100, 200));
            sample = Sample(monitor);
            Require(sample.Warning == "GPU 센서를 읽지 못했습니다." && sample.Disks.Single().Available && sample.DiskPercent == 5, "disk recovers alone");
            counters.Set("GPU Engine");
            sample = Sample(monitor);
            Require(sample.Warning == null && sample.Gpus.Single().Key == "gpu:controller:0" && !sample.Gpus[0].Available, "no GPU instance is not a failure");
            counters.Set("GPU Engine", Engine(1, SmallAdapter, 0, 3));
            sample = Sample(monitor);
            Require(sample.Warning == null && sample.Gpus.Single().Available && sample.GpuPercent == 3, "GPU recovers");
            counters.Objects.Remove("PhysicalDisk");
            sample = Sample(monitor);
            Require(sample.Warning == "디스크 센서를 읽지 못했습니다." && sample.Disks.Count == 0 && sample.Gpus.Single().Available, "disk fails alone");
        }

        private static void VerifyDisks()
        {
            var counters = new FakeCounters();
            counters.Set("GPU Engine");
            CounterRow total = Row("_Total", 50, 999, 999);
            counters.Set("PhysicalDisk", Row("1 D: E:", 1588, 10, 20), total, Row("0 C:", 7, 1, 2));
            SystemMonitor monitor = counters.Monitor("Only");
            SystemSnapshot sample = Sample(monitor);
            Require(sample.Disks.Select(disk => disk.Key + disk.Name + disk.Percent).SequenceEqual(new[] { "disk:0C:7", "disk:1D: E:100" }), "disk order, names and values above 100");
            Require(sample.Disks[0].Detail == "SSD · 1.0 TB · Fixture" && sample.Disks[1].Detail == "물리 저장장치", "disk details");
            Require(sample.DiskPercent == 100 && sample.DiskReadBytesPerSecond == 11 && sample.DiskWriteBytesPerSecond == 22, "disk totals");

            counters.Set("PhysicalDisk", Row("0 C:", 7, 1, 2), Row("1 D: E:", 0, 0, 0), Row("2", null, null, null), total);
            sample = Sample(monitor);
            Require(sample.Disks.Count == 3 && sample.Disks[2].Key == "disk:2" && sample.Disks[2].Name == "디스크 2" && !sample.Disks[2].Available, "an added disk is not a real 0%");
            Require(sample.Disks[1].Available && sample.Disks[1].Percent == 0, "an idle disk is a real 0%");
            counters.Set("PhysicalDisk", Row("0 C:", 7, 1, 2), Row("2 F:", 4, 5, 6), total);
            sample = Sample(monitor);
            Require(sample.Disks.Select(disk => disk.Key).SequenceEqual(new[] { "disk:0", "disk:2" }) && sample.Disks[1].Available && sample.Warning == null, "disk removed");
        }

        private static void VerifyWindowsCounters()
        {
            foreach (string[] missing in new[] { new[] { "No Such Object", "% Processor Time" }, new[] { "Processor", "No Such Counter" } })
            {
                bool failed = false;
                try { PerformanceCounters.Read(true, missing[0], missing[1]); }
                catch (InvalidOperationException) { failed = true; }
                Require(failed, "a missing Windows counter must fail");
            }
            CounterRow total = PerformanceCounters.Read(true, "Processor", "% Processor Time", "% Idle Time").Single(row => row.Name == "_Total");
            // Busy and idle time add up to about 100%; a rate from a single sample would be 0% for both.
            Require(total.Values[0] + total.Values[1] >= 50, "the first Windows reading is a real rate");
        }
    }
}
