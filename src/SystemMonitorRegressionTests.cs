using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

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
            VerifyRowReuse();
            VerifyWindowsCounters();
            log("PASS PC sensors: GPU adapters, engines and values above 100, missing counters with recovery, disks added and removed, first Windows reading");
            log("PASS PC sensors: rows used again, instances that appear, vanish, return or move between two readings, equal names, one reader through a failure");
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

            // Windows readings hand out the same rows again.
            foreach (CounterRow row in counters.Objects["GPU Engine"]) row.Values[0] = 21;
            sample = Sample(monitor);
            Require(sample.Gpus[0].Percent == 21 && sample.Gpus[1].Percent == 42, "new values in known rows");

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

        // A list as PDH returns it, with the given numbers in place of its raw values.
        private static RawItems[] Raw(params object[] namesAndNumbers)
        {
            int count = namesAndNumbers.Length / 2, position = count * CounterRows.ItemSize;
            IntPtr buffer = Marshal.AllocHGlobal(position + namesAndNumbers.OfType<string>().Sum(name => (name.Length + 1) * 2));
            for (int n = 0; n < count; n++)
            {
                char[] name = ((string)namesAndNumbers[n * 2] + "\0").ToCharArray();
                Marshal.WriteIntPtr(buffer, n * CounterRows.ItemSize, IntPtr.Add(buffer, position));
                Marshal.WriteInt32(buffer, n * CounterRows.ItemSize + CounterRows.ValueOffset, (int)namesAndNumbers[n * 2 + 1]);
                Marshal.Copy(name, 0, IntPtr.Add(buffer, position), name.Length);
                position += name.Length * 2;
            }
            return new[] { new RawItems { Buffer = buffer, Count = count } };
        }

        private static void VerifyRowReuse()
        {
            var rows = new CounterRows(1);
            Func<RawItems[], RawItems[], CounterRow[]> update = (earlier, latest) =>
            {
                // The difference of the numbers; a negative one is a value that could not be calculated.
                CounterRow[] result = rows.Update(earlier, latest, (column, before, now) =>
                    Marshal.ReadInt32(now) < Marshal.ReadInt32(before) ? (long?)null : Marshal.ReadInt32(now) - Marshal.ReadInt32(before)).ToArray();
                Marshal.FreeHGlobal(earlier[0].Buffer);
                if (latest != earlier) Marshal.FreeHGlobal(latest[0].Buffer);
                return result;
            };
            Func<CounterRow[], string> text = list => String.Join(" ", list.Select(row => row.Name + "=" + (row.Values[0] == null ? "?" : row.Values[0].ToString())));

            CounterRow[] first = update(Raw("a", 1, "b", 1, "c", 1), Raw("a", 2, "b", 3, "c", 4));
            Require(text(first) == "a=1 b=2 c=3", "first rows");
            CounterRow[] second = update(Raw("a", 5, "b", 5, "c", 5), Raw("a", 5, "b", 4, "c", 9));
            Require(second.SequenceEqual(first) && text(second) == "a=0 b=? c=4", "known rows are not used again or keep an old value: " + text(second));
            CounterRow[] changed = update(Raw("a", 1, "b", 1, "c", 1), Raw("new", 7, "a", 2, "c", 3));
            Require(text(changed) == "new=? a=1 c=2" && changed[1] == first[0] && changed[2] == first[2], "an instance that appears or vanishes between the readings: " + text(changed));
            CounterRow[] returned = update(Raw("a", 1, "c", 1, "new", 7), Raw("a", 2, "b", 9, "c", 3, "new", 8));
            Require(text(returned) == "a=1 b=? c=2 new=1" && returned[1] != first[1], "an instance that returns: " + text(returned));
            returned = update(Raw("a", 1, "b", 1, "c", 1, "new", 1), Raw("new", 5, "c", 4, "b", 3, "a", 2));
            Require(text(returned) == "new=4 c=3 b=2 a=1", "another order: " + text(returned));
            Require(update(Raw("a", 1), Raw()).Length == 0 && text(update(Raw("a", 1), Raw("a", 3))) == "a=2", "an empty list and the next one");
            // Equal names are one instance: each has a row and the last row has the value.
            Require(text(update(Raw("a", 1, "x", 1, "x", 2), Raw("x", 5, "a", 3, "x", 9))) == "x=? a=2 x=7", "equal names");
            Require(text(update(Raw("X", 1, "a", 1), Raw("x", 5, "A", 3))) == "x=4 A=2", "names that differ in case");
            RawItems[] once = Raw("a", 4, "b", 4);
            Require(text(update(once, once)) == "a=0 b=0", "a counter that needs one reading");
        }

        private static void VerifyWindowsCounters()
        {
            var counters = new PerformanceCounters();
            foreach (string[] missing in new[] { new[] { "No Such Object", "% Processor Time" }, new[] { "Processor", "No Such Counter" } })
            {
                bool failed = false;
                try { counters.Read(true, missing[0], missing[1]); }
                catch (InvalidOperationException) { failed = true; }
                Require(failed, "a missing Windows counter must fail");
            }
            CounterRow total = counters.Read(true, "Processor", "% Processor Time", "% Idle Time").Single(row => row.Name == "_Total");
            // Busy and idle time add up to about 100%; a rate from a single sample would be 0% for both.
            Require(total.Values[0] + total.Values[1] >= 50, "the first Windows reading is a real rate");
            CounterRow next = counters.Read(true, "Processor", "% Processor Time", "% Idle Time").Single(row => row.Name == "_Total");
            Require(next == total && next.Values[0] + next.Values[1] >= 50, "the next Windows reading is a real rate in the same row");
        }
    }
}
