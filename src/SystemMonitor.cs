using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CodexUsageMeter
{
    internal sealed class GpuSnapshot
    {
        public bool Available { get; set; }
        public int Index { get; set; }
        public string Key { get; set; }
        public string Name { get; set; }
        public double Percent { get; set; }
    }

    internal sealed class DiskSnapshot
    {
        public bool Available { get; set; }
        public int Index { get; set; }
        public string Key { get; set; }
        public string Name { get; set; }
        public string Detail { get; set; }
        public double Percent { get; set; }
        public double ReadBytesPerSecond { get; set; }
        public double WriteBytesPerSecond { get; set; }
    }

    internal sealed class NetworkSnapshot
    {
        public bool RatesAvailable { get; set; }
        public string Key { get; set; }
        public string Name { get; set; }
        public string Detail { get; set; }
        public bool Connected { get; set; }
        public long LinkSpeedBitsPerSecond { get; set; }
        public double ReceiveBytesPerSecond { get; set; }
        public double SendBytesPerSecond { get; set; }
        public double Percent { get; set; }
    }

    internal sealed class SystemSnapshot
    {
        public SystemSnapshot()
        {
            Gpus = new List<GpuSnapshot>();
            Disks = new List<DiskSnapshot>();
            Networks = new List<NetworkSnapshot>();
        }

        public double CpuPercent { get; set; }
        public bool CpuAvailable { get; set; }
        public bool MemoryAvailable { get; set; }
        public double GpuPercent { get; set; }
        public bool GpuAvailable { get; set; }
        public List<GpuSnapshot> Gpus { get; private set; }
        public double MemoryPercent { get; set; }
        public double MemoryUsedGb { get; set; }
        public double MemoryTotalGb { get; set; }
        public double DiskPercent { get; set; }
        public bool DiskAvailable { get; set; }
        public double DiskReadBytesPerSecond { get; set; }
        public double DiskWriteBytesPerSecond { get; set; }
        public List<DiskSnapshot> Disks { get; private set; }
        public double NetworkReceiveBytesPerSecond { get; set; }
        public double NetworkSendBytesPerSecond { get; set; }
        public List<NetworkSnapshot> Networks { get; private set; }
        public string Warning { get; set; }
        // How the history describes these readings, once it was asked.
        internal SystemHistoryMetrics Metrics { get; set; }
    }

    // One instance of a performance counter object, with one value per requested counter; null could not be measured.
    internal sealed class CounterRow
    {
        public string Name { get; set; }
        public long?[] Values { get; set; }
        // Taken from the name of a GPU engine once, because a row is used again.
        internal string GpuAdapter, GpuEngine;
    }

    internal delegate List<CounterRow> CounterReader(bool rates, string objectName, params string[] counterNames);

    // PDH_RAW_COUNTER_ITEM_W array in native memory; the names it points to follow in the same block.
    internal struct RawItems
    {
        internal IntPtr Buffer;
        internal int Count;
    }

    // The rows of one counter object. A GPU has hundreds of instances and nearly all of them return every second, so their rows and names are used again.
    internal sealed class CounterRows
    {
        internal delegate long? Calculation(int column, IntPtr before, IntPtr now);

        private sealed class Instance
        {
            internal string Name;
            internal CounterRow Row;
            // The instance listed after this one last time.
            internal Instance Next;
            internal IntPtr Before;
            internal int Listed, Measured;
        }

        internal static readonly int ItemSize = Marshal.SizeOf(typeof(PerformanceCounters.RawItem));
        internal static readonly int ValueOffset = Marshal.OffsetOf(typeof(PerformanceCounters.RawItem), "Value").ToInt32();
        private const int Equal = 2;
        private readonly int _columns;
        private readonly Dictionary<string, Instance> _instances = new Dictionary<string, Instance>(StringComparer.OrdinalIgnoreCase);
        private readonly Instance _first = new Instance();
        private readonly List<CounterRow> _rows = new List<CounterRow>();
        private int _pass;

        internal CounterRows(int columns) { _columns = columns; }
        internal int Columns { get { return _columns; } }

        // The rows stay valid until the next call.
        internal List<CounterRow> Update(RawItems[] earlier, RawItems[] latest, Calculation calculate)
        {
            _rows.Clear();
            int listed = ++_pass, known = 0;
            Instance last = _first;
            for (int index = 0; index < latest[0].Count; index++)
            {
                last = Find(latest[0], index, last);
                if (last.Listed != listed) known++;
                // Of equal names every one has a row, and the last row has the values.
                if (last.Listed == listed || last.Row == null || last.Row.Name != last.Name) last.Row = new CounterRow { Name = last.Name, Values = new long?[_columns] };
                else Array.Clear(last.Row.Values, 0, _columns);
                last.Listed = listed;
                _rows.Add(last.Row);
            }
            for (int column = 0; column < _columns; column++)
            {
                int measured = ++_pass;
                last = _first;
                for (int index = 0; index < earlier[column].Count; index++)
                {
                    last = Find(earlier[column], index, last);
                    last.Before = Value(earlier[column], index);
                    last.Measured = measured;
                }
                last = _first;
                for (int index = 0; index < latest[column].Count; index++)
                {
                    last = Find(latest[column], index, last);
                    if (last.Listed != listed || last.Measured != measured) continue;
                    long? value = calculate(column, last.Before, Value(latest[column], index));
                    if (value != null) last.Row.Values[column] = value;
                }
            }
            if (_instances.Count > known) Forget(listed);
            return _rows;
        }

        // Windows keeps the order of the instances, so a name is only read where the list differs from the last one.
        private Instance Find(RawItems items, int index, Instance last)
        {
            IntPtr name = Marshal.ReadIntPtr(items.Buffer, index * ItemSize);
            Instance next = last.Next;
            if (next != null && CompareStringOrdinal(name, -1, next.Name, -1, false) == Equal) return next;
            string text = Marshal.PtrToStringUni(name);
            if (!_instances.TryGetValue(text, out next)) _instances.Add(text, next = new Instance());
            if (next.Name != text) next.Name = text;
            last.Next = next;
            return next;
        }

        private static IntPtr Value(RawItems items, int index) { return IntPtr.Add(items.Buffer, index * ItemSize + ValueOffset); }

        private void Forget(int listed)
        {
            foreach (KeyValuePair<string, Instance> entry in new List<KeyValuePair<string, Instance>>(_instances))
            {
                if (entry.Value.Listed == listed) continue;
                _instances.Remove(entry.Key);
                // Another instance may still point here; without a name it is not found again.
                entry.Value.Name = null;
                entry.Value.Next = null;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int CompareStringOrdinal(IntPtr left, int leftLength, string right, int rightLength, bool ignoreCase);
    }

    internal sealed class PerformanceCounters
    {
        private const uint NoData = 0x800007D5;
        private const uint MoreData = 0x800007D2;
        // PDH_FMT_LARGE | PDH_FMT_NOCAP100: whole numbers rounded down and not cut at 100, as WMI's formatted classes give them.
        private const uint WholeUncapped = 0x8400;
        private readonly Dictionary<string, CounterRows> _objects = new Dictionary<string, CounterRows>();

        // The rows of an object stay valid until it is read again.
        internal List<CounterRow> Read(bool rates, string objectName, params string[] counterNames)
        {
            IntPtr[] counters = new IntPtr[counterNames.Length];
            RawItems[] earlier = new RawItems[counters.Length];
            RawItems[] latest = rates ? new RawItems[counters.Length] : earlier;
            IntPtr query;
            Check(PdhOpenQuery(null, IntPtr.Zero, out query));
            try
            {
                for (int index = 0; index < counters.Length; index++)
                    Check(PdhAddEnglishCounter(query, "\\" + objectName + "(*)\\" + counterNames[index], IntPtr.Zero, out counters[index]));
                if (!Collect(query)) return new List<CounterRow>();
                ReadRaw(counters, earlier);
                if (rates)
                {
                    // A rate needs two samples. WMI's formatted classes take theirs a quarter of a second apart too.
                    Thread.Sleep(250);
                    if (!Collect(query)) return new List<CounterRow>();
                    ReadRaw(counters, latest);
                }
                CounterRows rows;
                if (!_objects.TryGetValue(objectName, out rows) || rows.Columns != counters.Length) _objects[objectName] = rows = new CounterRows(counters.Length);
                // Each instance is calculated by itself: PdhGetFormattedCounterArray fails for the whole list when the instance it puts first is new.
                return rows.Update(earlier, latest, delegate(int column, IntPtr before, IntPtr now)
                {
                    WholeValue result;
                    // Status 0 is valid data and 1 new data.
                    return PdhCalculateCounterFromRawValue(counters[column], WholeUncapped, now, before, out result) == 0 && result.Status <= 1 ? result.Value : (long?)null;
                });
            }
            finally
            {
                PdhCloseQuery(query);
                foreach (RawItems items in earlier) Marshal.FreeHGlobal(items.Buffer);
                if (rates) foreach (RawItems items in latest) Marshal.FreeHGlobal(items.Buffer);
            }
        }

        private static void ReadRaw(IntPtr[] counters, RawItems[] items)
        {
            for (int index = 0; index < counters.Length; index++)
            {
                uint size = 0;
                uint count;
                uint status = PdhGetRawCounterArray(counters[index], ref size, out count, IntPtr.Zero);
                if (status == 0 || status == NoData) continue;
                if (status != MoreData) Check(status);
                items[index].Buffer = Marshal.AllocHGlobal((int)size);
                Check(PdhGetRawCounterArray(counters[index], ref size, out count, items[index].Buffer));
                items[index].Count = (int)count;
            }
        }

        // False when the object exists but has no instance now.
        private static bool Collect(IntPtr query)
        {
            uint status = PdhCollectQueryData(query);
            if (status == NoData) return false;
            Check(status);
            return true;
        }

        private static void Check(uint status)
        {
            if (status != 0) throw new InvalidOperationException("PDH 0x" + status.ToString("X8"));
        }

        // PDH_RAW_COUNTER, PDH_RAW_COUNTER_ITEM_W and the whole-number form of PDH_FMT_COUNTERVALUE.
        [StructLayout(LayoutKind.Sequential)]
        internal struct RawValue { public uint Status; public uint TimeLow; public uint TimeHigh; public long First; public long Second; public uint MultiCount; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RawItem { public IntPtr Name; public RawValue Value; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WholeValue { public uint Status; public long Value; }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);

        // Counter names follow the Windows language; only this function takes the English ones everywhere.
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhGetRawCounterArray(IntPtr counter, ref uint size, out uint count, IntPtr buffer);

        [DllImport("pdh.dll")]
        private static extern uint PdhCalculateCounterFromRawValue(IntPtr counter, uint format, IntPtr now, IntPtr before, out WholeValue result);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);
    }

    internal sealed class SystemMonitor
    {
        internal sealed class DiskDescriptor
        {
            public string Model;
            public string Media;
            public ulong Size;
        }

        internal sealed class GpuDescriptor
        {
            public string DeviceId;
            public string Name;
        }

        private readonly object _sampleLock;
        private readonly CounterReader _readCounters;
        private readonly Stopwatch _networkClock;
        private readonly Dictionary<string, long> _previousNetworkReceived;
        private readonly Dictionary<string, long> _previousNetworkSent;
        private readonly Dictionary<int, DiskDescriptor> _diskDescriptors;
        private readonly List<GpuDescriptor> _gpuDescriptors;
        private readonly HashSet<string> _physicalNetworkIds;
        private ulong _previousIdle;
        private ulong _previousKernel;
        private ulong _previousUser;

        public SystemMonitor() : this(new PerformanceCounters().Read, LoadDiskDescriptors(), LoadGpuDescriptors()) { }

        internal SystemMonitor(CounterReader readCounters, Dictionary<int, DiskDescriptor> diskDescriptors, List<GpuDescriptor> gpuDescriptors)
        {
            _sampleLock = new object();
            _readCounters = readCounters;
            _networkClock = Stopwatch.StartNew();
            _previousNetworkReceived = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            _previousNetworkSent = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            _diskDescriptors = diskDescriptors;
            _gpuDescriptors = gpuDescriptors;
            _physicalNetworkIds = LoadPhysicalNetworkIds();
        }

        public Task<SystemSnapshot> SampleAsync()
        {
            return Task.Run<SystemSnapshot>((Func<SystemSnapshot>)SampleCore);
        }

        private SystemSnapshot SampleCore()
        {
            lock (_sampleLock)
            {
                SystemSnapshot snapshot = new SystemSnapshot();
                List<string> warnings = new List<string>();
                try { snapshot.CpuPercent = ReadCpu(); snapshot.CpuAvailable = true; } catch { warnings.Add("CPU"); }
                try { ReadMemory(snapshot); } catch { warnings.Add("RAM"); }
                try { ReadDisk(snapshot); } catch { warnings.Add("디스크"); }
                try { ReadGpu(snapshot); } catch { warnings.Add("GPU"); }
                try { ReadNetwork(snapshot); } catch { warnings.Add("네트워크"); }
                if (warnings.Count > 0)
                {
                    snapshot.Warning = String.Join(", ", warnings.ToArray()) + " 센서를 읽지 못했습니다.";
                }
                return snapshot;
            }
        }

        private double ReadCpu()
        {
            FileTime idleTime;
            FileTime kernelTime;
            FileTime userTime;
            if (!GetSystemTimes(out idleTime, out kernelTime, out userTime))
            {
                throw new InvalidOperationException("GetSystemTimes 실패");
            }
            ulong idle = ToUInt64(idleTime);
            ulong kernel = ToUInt64(kernelTime);
            ulong user = ToUInt64(userTime);
            ulong idleDelta = idle - _previousIdle;
            ulong totalDelta = (kernel - _previousKernel) + (user - _previousUser);
            _previousIdle = idle;
            _previousKernel = kernel;
            _previousUser = user;
            return totalDelta == 0 ? 0.0 : Clamp(100.0 * (totalDelta - Math.Min(idleDelta, totalDelta)) / totalDelta);
        }

        private static void ReadMemory(SystemSnapshot snapshot)
        {
            MemoryStatus status = new MemoryStatus();
            status.Length = (uint)Marshal.SizeOf(typeof(MemoryStatus));
            if (!GlobalMemoryStatusEx(ref status)) throw new InvalidOperationException("GlobalMemoryStatusEx 실패");
            snapshot.MemoryTotalGb = status.TotalPhysical / 1073741824.0;
            snapshot.MemoryUsedGb = (status.TotalPhysical - status.AvailablePhysical) / 1073741824.0;
            snapshot.MemoryPercent = Clamp(status.MemoryLoad);
            snapshot.MemoryAvailable = true;
        }

        private void ReadDisk(SystemSnapshot snapshot)
        {
            foreach (CounterRow item in _readCounters(true, "PhysicalDisk", "% Disk Time", "Disk Read Bytes/sec", "Disk Write Bytes/sec"))
            {
                string instanceName = item.Name;
                if (String.IsNullOrWhiteSpace(instanceName) || String.Equals(instanceName, "_Total", StringComparison.OrdinalIgnoreCase)) continue;
                int index = ParseLeadingInteger(instanceName);
                DiskDescriptor descriptor;
                _diskDescriptors.TryGetValue(index, out descriptor);
                DiskSnapshot disk = new DiskSnapshot();
                disk.Index = index;
                disk.Key = "disk:" + index.ToString();
                disk.Name = FormatDiskName(instanceName);
                disk.Detail = FormatDiskDetail(descriptor);
                disk.Percent = Clamp(item.Values[0] ?? 0L);
                disk.ReadBytesPerSecond = Math.Max(0L, item.Values[1] ?? 0L);
                disk.WriteBytesPerSecond = Math.Max(0L, item.Values[2] ?? 0L);
                disk.Available = item.Values[0] != null && item.Values[1] != null && item.Values[2] != null;
                snapshot.Disks.Add(disk);
                snapshot.DiskPercent = Math.Max(snapshot.DiskPercent, disk.Percent);
                snapshot.DiskReadBytesPerSecond += disk.ReadBytesPerSecond;
                snapshot.DiskWriteBytesPerSecond += disk.WriteBytesPerSecond;
            }
            snapshot.Disks.Sort(delegate(DiskSnapshot left, DiskSnapshot right) { return left.Index.CompareTo(right.Index); });
            snapshot.DiskAvailable = snapshot.Disks.Count > 0;
        }

        private void ReadGpu(SystemSnapshot snapshot)
        {
            Dictionary<string, Dictionary<string, double>> adapterEngines = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> adapterInstanceCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            // A process that just started has no reading yet, so only an adapter without any reading is unavailable.
            HashSet<string> measuredAdapters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CounterRow item in _readCounters(true, "GPU Engine", "Utilization Percentage"))
            {
                if (item.GpuEngine == null)
                {
                    string adapterName = GetGpuAdapterKey(item.Name);
                    string engineName = GetGpuEngineKey(item.Name);
                    if (String.IsNullOrWhiteSpace(adapterName) || String.IsNullOrWhiteSpace(engineName)) continue;
                    // Hundreds of rows share a few names.
                    item.GpuAdapter = String.Intern(adapterName);
                    item.GpuEngine = String.Intern(engineName);
                }
                string adapterKey = item.GpuAdapter;
                string engineKey = item.GpuEngine;
                if (item.Values[0] != null) measuredAdapters.Add(adapterKey);
                Dictionary<string, double> engines;
                if (!adapterEngines.TryGetValue(adapterKey, out engines))
                {
                    engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    adapterEngines.Add(adapterKey, engines);
                }
                double current;
                engines.TryGetValue(engineKey, out current);
                engines[engineKey] = current + Math.Max(0L, item.Values[0] ?? 0L);
                int instanceCount;
                adapterInstanceCounts.TryGetValue(adapterKey, out instanceCount);
                adapterInstanceCounts[adapterKey] = instanceCount + 1;
            }

            Dictionary<string, long> committedMemory = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (CounterRow item in _readCounters(false, "GPU Adapter Memory", "Total Committed"))
                {
                    string key = NormalizeGpuKey(item.Name);
                    if (!String.IsNullOrWhiteSpace(key)) committedMemory[key] = item.Values[0] ?? 0L;
                }
            }
            catch { }

            List<string> adapterKeys = new List<string>(adapterEngines.Keys);
            adapterKeys.Sort(delegate(string left, string right)
            {
                long leftMemory;
                long rightMemory;
                committedMemory.TryGetValue(left, out leftMemory);
                committedMemory.TryGetValue(right, out rightMemory);
                int memoryOrder = rightMemory.CompareTo(leftMemory);
                if (memoryOrder != 0) return memoryOrder;
                int leftCount;
                int rightCount;
                adapterInstanceCounts.TryGetValue(left, out leftCount);
                adapterInstanceCounts.TryGetValue(right, out rightCount);
                int countOrder = rightCount.CompareTo(leftCount);
                return countOrder != 0 ? countOrder : String.Compare(left, right, StringComparison.OrdinalIgnoreCase);
            });
            int gpuCount = _gpuDescriptors.Count > 0 ? _gpuDescriptors.Count : adapterKeys.Count;
            for (int index = 0; index < gpuCount; index++)
            {
                double busiestEngine = 0.0;
                string engineAdapterKey = index < adapterKeys.Count ? adapterKeys[index] : null;
                Dictionary<string, double> engines;
                if (engineAdapterKey != null && adapterEngines.TryGetValue(engineAdapterKey, out engines))
                {
                    foreach (double value in engines.Values) busiestEngine = Math.Max(busiestEngine, value);
                }
                GpuSnapshot gpu = new GpuSnapshot();
                gpu.Index = index;
                gpu.Key = "gpu:" + (engineAdapterKey ?? ("controller:" + index.ToString()));
                gpu.Name = index < _gpuDescriptors.Count ? _gpuDescriptors[index].Name : "그래픽 어댑터";
                gpu.Percent = Clamp(busiestEngine);
                gpu.Available = engineAdapterKey != null && measuredAdapters.Contains(engineAdapterKey);
                snapshot.Gpus.Add(gpu);
                snapshot.GpuPercent = Math.Max(snapshot.GpuPercent, gpu.Percent);
            }
            snapshot.GpuAvailable = snapshot.Gpus.Count > 0;
        }

        private void ReadNetwork(SystemSnapshot snapshot)
        {
            double seconds = Math.Max(0.001, _networkClock.Elapsed.TotalSeconds);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback || adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                string normalizedId = NormalizeNetworkId(adapter.Id);
                bool knownPhysical = _physicalNetworkIds.Contains(normalizedId);
                if (_physicalNetworkIds.Count > 0 && !knownPhysical) continue;
                if (_physicalNetworkIds.Count == 0 && adapter.OperationalStatus != OperationalStatus.Up) continue;

                long received = 0;
                long sent = 0;
                bool countersAvailable = false;
                try
                {
                    IPv4InterfaceStatistics stats = adapter.GetIPv4Statistics();
                    received = stats.BytesReceived;
                    sent = stats.BytesSent;
                    countersAvailable = true;
                }
                catch { }

                double receiveRate = 0.0;
                double sendRate = 0.0;
                long previousReceived;
                long previousSent;
                bool ratesAvailable = countersAvailable &&
                    _previousNetworkReceived.TryGetValue(normalizedId, out previousReceived) && received >= previousReceived &&
                    _previousNetworkSent.TryGetValue(normalizedId, out previousSent) && sent >= previousSent;
                if (countersAvailable && _previousNetworkReceived.TryGetValue(normalizedId, out previousReceived) && received >= previousReceived)
                    receiveRate = (received - previousReceived) / seconds;
                if (countersAvailable && _previousNetworkSent.TryGetValue(normalizedId, out previousSent) && sent >= previousSent)
                    sendRate = (sent - previousSent) / seconds;
                if (countersAvailable)
                {
                    _previousNetworkReceived[normalizedId] = received;
                    _previousNetworkSent[normalizedId] = sent;
                }
                seen.Add(normalizedId);

                long speed = Math.Max(0L, adapter.Speed);
                NetworkSnapshot network = new NetworkSnapshot();
                network.Key = "network:" + normalizedId;
                network.Name = String.IsNullOrWhiteSpace(adapter.Name) ? adapter.Description : adapter.Name;
                network.Detail = adapter.Description;
                network.Connected = adapter.OperationalStatus == OperationalStatus.Up;
                network.RatesAvailable = ratesAvailable && network.Connected;
                network.LinkSpeedBitsPerSecond = speed;
                network.ReceiveBytesPerSecond = receiveRate;
                network.SendBytesPerSecond = sendRate;
                network.Percent = speed > 0 ? Clamp(100.0 * ((receiveRate + sendRate) * 8.0) / speed) : 0.0;
                snapshot.Networks.Add(network);
                snapshot.NetworkReceiveBytesPerSecond += receiveRate;
                snapshot.NetworkSendBytesPerSecond += sendRate;
            }
            RemoveMissingNetworkCounters(_previousNetworkReceived, seen);
            RemoveMissingNetworkCounters(_previousNetworkSent, seen);
            snapshot.Networks.Sort(delegate(NetworkSnapshot left, NetworkSnapshot right)
            {
                int connected = right.Connected.CompareTo(left.Connected);
                return connected != 0 ? connected : String.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            _networkClock.Restart();
        }

        private static Dictionary<int, DiskDescriptor> LoadDiskDescriptors()
        {
            Dictionary<int, DiskDescriptor> descriptors = new Dictionary<int, DiskDescriptor>();
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("root\\CIMV2", "SELECT Index,Model,Size FROM Win32_DiskDrive"))
                {
                    foreach (ManagementObject item in searcher.Get())
                    {
                        using (item)
                        {
                            int index = Convert.ToInt32(item["Index"]);
                            descriptors[index] = new DiskDescriptor { Model = Convert.ToString(item["Model"]), Size = SafeUInt64(item["Size"]), Media = "저장장치" };
                        }
                    }
                }
            }
            catch { }
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "root\\Microsoft\\Windows\\Storage", "SELECT DeviceId,FriendlyName,MediaType,Size FROM MSFT_PhysicalDisk"))
                {
                    foreach (ManagementObject item in searcher.Get())
                    {
                        using (item)
                        {
                            int index;
                            if (!Int32.TryParse(Convert.ToString(item["DeviceId"]), out index)) continue;
                            DiskDescriptor descriptor;
                            if (!descriptors.TryGetValue(index, out descriptor))
                            {
                                descriptor = new DiskDescriptor();
                                descriptors[index] = descriptor;
                            }
                            string name = Convert.ToString(item["FriendlyName"]);
                            if (!String.IsNullOrWhiteSpace(name)) descriptor.Model = name;
                            ulong size = SafeUInt64(item["Size"]);
                            if (size > 0) descriptor.Size = size;
                            descriptor.Media = MediaTypeName(Convert.ToInt32(item["MediaType"]));
                        }
                    }
                }
            }
            catch { }
            return descriptors;
        }

        private static List<GpuDescriptor> LoadGpuDescriptors()
        {
            List<GpuDescriptor> descriptors = new List<GpuDescriptor>();
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "root\\CIMV2", "SELECT DeviceID,Name,PNPDeviceID FROM Win32_VideoController"))
                {
                    foreach (ManagementObject item in searcher.Get())
                    {
                        using (item)
                        {
                            string pnpId = Convert.ToString(item["PNPDeviceID"]);
                            if (String.IsNullOrWhiteSpace(pnpId) || !pnpId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)) continue;
                            descriptors.Add(new GpuDescriptor { DeviceId = Convert.ToString(item["DeviceID"]), Name = Convert.ToString(item["Name"]) });
                        }
                    }
                }
            }
            catch { }
            descriptors.Sort(delegate(GpuDescriptor left, GpuDescriptor right) { return String.Compare(left.DeviceId, right.DeviceId, StringComparison.OrdinalIgnoreCase); });
            return descriptors;
        }

        private static HashSet<string> LoadPhysicalNetworkIds()
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "root\\CIMV2", "SELECT GUID FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE AND NetEnabled = TRUE"))
                {
                    foreach (ManagementObject item in searcher.Get())
                    {
                        using (item)
                        {
                            string id = NormalizeNetworkId(Convert.ToString(item["GUID"]));
                            if (!String.IsNullOrWhiteSpace(id)) ids.Add(id);
                        }
                    }
                }
            }
            catch { }
            return ids;
        }

        private static string GetGpuAdapterKey(string instanceName)
        {
            if (String.IsNullOrWhiteSpace(instanceName)) return null;
            int luid = instanceName.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
            int engine = luid < 0 ? -1 : instanceName.IndexOf("_eng_", luid, StringComparison.OrdinalIgnoreCase);
            return luid < 0 || engine <= luid ? null : instanceName.Substring(luid, engine - luid);
        }

        private static string GetGpuEngineKey(string instanceName)
        {
            if (String.IsNullOrWhiteSpace(instanceName)) return null;
            int engine = instanceName.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase);
            if (engine < 0) return null;
            int type = instanceName.IndexOf("_engtype_", engine, StringComparison.OrdinalIgnoreCase);
            return type > engine ? instanceName.Substring(engine, type - engine) : instanceName.Substring(engine);
        }

        private static string NormalizeGpuKey(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            string normalized = value.Trim();
            return normalized.StartsWith("_", StringComparison.Ordinal) ? normalized : "_" + normalized;
        }

        private static int ParseLeadingInteger(string value)
        {
            int end = 0;
            while (end < value.Length && Char.IsDigit(value[end])) end++;
            int parsed;
            return end > 0 && Int32.TryParse(value.Substring(0, end), out parsed) ? parsed : 0;
        }

        internal static string FormatDiskName(string instanceName)
        {
            int separator = instanceName.IndexOf(' ');
            string volumes = separator < 0 ? String.Empty : instanceName.Substring(separator + 1).Trim();
            return String.IsNullOrWhiteSpace(volumes) ? "디스크 " + ParseLeadingInteger(instanceName).ToString() : volumes;
        }

        private static string FormatDiskDetail(DiskDescriptor descriptor)
        {
            if (descriptor == null) return "물리 저장장치";
            List<string> parts = new List<string>();
            if (!String.IsNullOrWhiteSpace(descriptor.Media)) parts.Add(descriptor.Media);
            if (descriptor.Size > 0) parts.Add(FormatCapacity(descriptor.Size));
            if (!String.IsNullOrWhiteSpace(descriptor.Model)) parts.Add(descriptor.Model.Trim());
            return String.Join(" · ", parts.ToArray());
        }

        private static string MediaTypeName(int mediaType)
        {
            if (mediaType == 3) return "HDD";
            if (mediaType == 4) return "SSD";
            if (mediaType == 5) return "SCM";
            return "저장장치";
        }

        private static string FormatCapacity(ulong bytes)
        {
            double gb = bytes / 1000000000.0;
            return gb >= 1000.0 ? (gb / 1000.0).ToString("0.0") + " TB" : gb.ToString("0") + " GB";
        }

        private static string NormalizeNetworkId(string value)
        {
            return String.IsNullOrWhiteSpace(value) ? String.Empty : value.Trim().Trim('{', '}').ToUpperInvariant();
        }

        private static void RemoveMissingNetworkCounters(Dictionary<string, long> values, HashSet<string> seen)
        {
            List<string> remove = new List<string>();
            foreach (string key in values.Keys) if (!seen.Contains(key)) remove.Add(key);
            foreach (string key in remove) values.Remove(key);
        }

        private static ulong SafeUInt64(object value)
        {
            try { return value == null ? 0UL : Convert.ToUInt64(value); }
            catch { return 0UL; }
        }

        private static double Clamp(double value) { return Math.Max(0.0, Math.Min(100.0, value)); }
        private static ulong ToUInt64(FileTime value) { return ((ulong)value.High << 32) | value.Low; }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileTime { public uint Low; public uint High; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MemoryStatus
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhysical;
            public ulong AvailablePhysical;
            public ulong TotalPageFile;
            public ulong AvailablePageFile;
            public ulong TotalVirtual;
            public ulong AvailableVirtual;
            public ulong AvailableExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);
    }
}
