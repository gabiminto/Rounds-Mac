using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace RoundsTraceRecorder
{
    public struct PlayerInputSample
    {
        public float MoveX;
        public bool Jump;
        public float AimX;
        public float AimY;
        public bool Shoot;
        public bool Block;
    }

    public struct PlayerSample
    {
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float Hp;
        public float MaxHp;
        public int Ammo;
        public bool Reloading;
        public float BlockCd;
        public bool Blocking;
        public PlayerInputSample Input;
    }

    public struct BulletSample
    {
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float Dmg;
        public float Size;
        public int Owner;
    }

    /// <summary>
    /// Pure value-type 60 Hz frame snapshot with 12 fixed inline bullet slots.
    /// Zero heap references -> zero GC allocations and zero GC scan overhead.
    /// </summary>
    public struct TraceFrame
    {
        public const int MaxBullets = 12;

        public int Tick;
        public PlayerSample P0;
        public PlayerSample P1;
        public int BulletCount;

        public BulletSample B0;
        public BulletSample B1;
        public BulletSample B2;
        public BulletSample B3;
        public BulletSample B4;
        public BulletSample B5;
        public BulletSample B6;
        public BulletSample B7;
        public BulletSample B8;
        public BulletSample B9;
        public BulletSample B10;
        public BulletSample B11;

        public void SetBullet(int index, in BulletSample b)
        {
            switch (index)
            {
                case 0: B0 = b; break;
                case 1: B1 = b; break;
                case 2: B2 = b; break;
                case 3: B3 = b; break;
                case 4: B4 = b; break;
                case 5: B5 = b; break;
                case 6: B6 = b; break;
                case 7: B7 = b; break;
                case 8: B8 = b; break;
                case 9: B9 = b; break;
                case 10: B10 = b; break;
                case 11: B11 = b; break;
            }
        }

        public BulletSample GetBullet(int index)
        {
            switch (index)
            {
                case 0: return B0;
                case 1: return B1;
                case 2: return B2;
                case 3: return B3;
                case 4: return B4;
                case 5: return B5;
                case 6: return B6;
                case 7: return B7;
                case 8: return B8;
                case 9: return B9;
                case 10: return B10;
                case 11: return B11;
                default: return default;
            }
        }
    }

    public sealed class TraceBatch
    {
        public TraceFrame[] Frames;
        public int Count;
        public int StartIndex;
        public bool Wrapped;
        public string MapName;
        public string[] P0Cards;
        public string[] P1Cards;
    }

    /// <summary>
    /// Pre-allocated fixed-capacity ring buffer for zero-GC 60 Hz frame capture.
    /// Recycles backing TraceFrame[] arrays via a small pool so round flushes
    /// do not allocate on Unity's FixedUpdate thread.
    /// </summary>
    public sealed class TraceBuffer
    {
        public const int DefaultCapacity = 7200; // 120 seconds at 60 Hz

        private readonly int _capacity;
        private readonly ConcurrentBag<TraceFrame[]> _pool = new ConcurrentBag<TraceFrame[]>();
        private TraceFrame[] _frames;
        private int _writeIndex;
        private int _count;
        private bool _wrapped;

        public int Capacity => _capacity;
        public int Count => _count;

        public TraceBuffer(int capacity = DefaultCapacity, int prewarmBuffers = 2)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity = capacity;
            _frames = new TraceFrame[capacity];
            for (int i = 1; i < prewarmBuffers; i++)
            {
                _pool.Add(new TraceFrame[capacity]);
            }
        }

        /// <summary>
        /// Reserves the next TraceFrame slot by ref with zero allocations.
        /// Caller fills Tick, P0, P1, BulletCount, and SetBullet().
        /// </summary>
        public ref TraceFrame BeginCaptureSlot()
        {
            int idx = _writeIndex;
            _writeIndex++;
            if (_writeIndex >= _capacity)
            {
                _writeIndex = 0;
                _wrapped = true;
            }
            if (_count < _capacity)
            {
                _count++;
            }
            _frames[idx].BulletCount = 0;
            return ref _frames[idx];
        }

        /// <summary>
        /// Convenience zero-allocation struct copy capture (also used by benchmarks).
        /// </summary>
        public void Capture(in TraceFrame frame)
        {
            int idx = _writeIndex;
            _frames[idx] = frame;
            _writeIndex++;
            if (_writeIndex >= _capacity)
            {
                _writeIndex = 0;
                _wrapped = true;
            }
            if (_count < _capacity)
            {
                _count++;
            }
        }

        public void Clear()
        {
            _writeIndex = 0;
            _count = 0;
            _wrapped = false;
        }

        /// <summary>
        /// Detaches the filled buffer for background JSONL serialization and swaps
        /// in a pre-allocated buffer from the pool. Returns null if empty.
        /// </summary>
        public TraceBatch DetachBatch(string mapName, string[] p0Cards, string[] p1Cards)
        {
            if (_count == 0)
                return null;

            TraceFrame[] detached = _frames;
            int count = _count;
            int startIndex = _wrapped ? _writeIndex : 0;
            bool wrapped = _wrapped;

            if (!_pool.TryTake(out _frames))
            {
                _frames = new TraceFrame[_capacity];
            }
            _writeIndex = 0;
            _count = 0;
            _wrapped = false;

            return new TraceBatch
            {
                Frames = detached,
                Count = count,
                StartIndex = startIndex,
                Wrapped = wrapped,
                MapName = string.IsNullOrEmpty(mapName) ? "Unknown" : mapName,
                P0Cards = p0Cards ?? Array.Empty<string>(),
                P1Cards = p1Cards ?? Array.Empty<string>()
            };
        }

        public void ReturnArray(TraceFrame[] array)
        {
            if (array != null && array.Length == _capacity && _pool.Count < 4)
            {
                _pool.Add(array);
            }
        }
    }

    /// <summary>
    /// Background thread JSONL trace writer with oldest-first disk quota pruning.
    /// Zero disk I/O or string allocation ever happens on Unity's main thread.
    /// </summary>
    public sealed class TraceWriter : IDisposable
    {
        private readonly string _tracesDir;
        private readonly TraceBuffer _bufferPool;
        private readonly Action<string> _logInfo;
        private readonly Action<string> _logError;
        private readonly ConcurrentQueue<TraceBatch> _queue = new ConcurrentQueue<TraceBatch>();
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private readonly Thread _worker;
        private volatile bool _stopRequested;
        private long _maxTotalBytes;
        private int _writtenFilesCount;

        public long MaxTotalBytes
        {
            get => Interlocked.Read(ref _maxTotalBytes);
            set => Interlocked.Exchange(ref _maxTotalBytes, Math.Max(1024L * 1024L, value));
        }

        public int WrittenFilesCount => Volatile.Read(ref _writtenFilesCount);

        public TraceWriter(
            string tracesDir,
            TraceBuffer bufferPool,
            long maxTotalBytes = 50L * 1024L * 1024L,
            Action<string> logInfo = null,
            Action<string> logError = null)
        {
            _tracesDir = tracesDir;
            _bufferPool = bufferPool;
            _maxTotalBytes = Math.Max(1024L * 1024L, maxTotalBytes);
            _logInfo = logInfo;
            _logError = logError;

            _worker = new Thread(WorkerLoop)
            {
                Name = "RoundsTraceRecorder-Writer",
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal
            };
            _worker.Start();
        }

        public void Enqueue(TraceBatch batch)
        {
            if (batch == null || batch.Count <= 0) return;
            _queue.Enqueue(batch);
            _signal.Set();
        }

        public void Dispose()
        {
            _stopRequested = true;
            _signal.Set();
            try
            {
                if (_worker.IsAlive)
                    _worker.Join(3000);
            }
            catch
            {
                // Ignore thread join timeout on shutdown
            }
            _signal.Dispose();
        }

        private void WorkerLoop()
        {
            var sb = new StringBuilder(1024);
            while (true)
            {
                while (_queue.TryDequeue(out TraceBatch batch))
                {
                    try
                    {
                        WriteBatch(batch, sb);
                    }
                    catch (Exception ex)
                    {
                        _logError?.Invoke($"Failed to write trace batch: {ex.Message}");
                    }
                    finally
                    {
                        _bufferPool?.ReturnArray(batch.Frames);
                    }
                }

                if (_stopRequested)
                    break;

                _signal.WaitOne(500);
            }
        }

        private void WriteBatch(TraceBatch batch, StringBuilder sb)
        {
            Directory.CreateDirectory(_tracesDir);

            string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            string filePath = Path.Combine(_tracesDir, $"trace_{stamp}.jsonl");

            string p0CardsJson = FormatStringArrayJson(batch.P0Cards);
            string p1CardsJson = FormatStringArrayJson(batch.P1Cards);
            string escapedMap = EscapeJsonString(batch.MapName);

            using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read, 65536))
            using (var sw = new StreamWriter(fs, new UTF8Encoding(false), 65536))
            {
                int cap = batch.Frames.Length;
                int count = batch.Count;
                int start = batch.StartIndex;

                for (int i = 0; i < count; i++)
                {
                    int idx = batch.Wrapped ? ((start + i) % cap) : i;
                    FormatFrameJson(sb, in batch.Frames[idx], escapedMap, p0CardsJson, p1CardsJson);
                    sw.WriteLine(sb.ToString());
                }
            }

            Interlocked.Increment(ref _writtenFilesCount);
            _logInfo?.Invoke($"Saved {batch.Count} frames ({batch.MapName}) -> {Path.GetFileName(filePath)}");

            PruneOldTraces();
        }

        private void PruneOldTraces()
        {
            long limit = MaxTotalBytes;
            try
            {
                var dir = new DirectoryInfo(_tracesDir);
                if (!dir.Exists) return;

                FileInfo[] files = dir.GetFiles("trace_*.jsonl");
                long total = 0;
                for (int i = 0; i < files.Length; i++)
                    total += files[i].Length;

                if (total <= limit) return;

                Array.Sort(files, (a, b) => a.CreationTimeUtc.CompareTo(b.CreationTimeUtc));

                for (int i = 0; i < files.Length && total > limit; i++)
                {
                    // Always keep at least the newest file
                    if (i == files.Length - 1) break;
                    long len = files[i].Length;
                    try
                    {
                        files[i].Delete();
                        total -= len;
                    }
                    catch
                    {
                        // Ignore file-in-use errors
                    }
                }
            }
            catch
            {
                // Non-fatal
            }
        }

        public static string FormatFrameToJsonLine(
            in TraceFrame frame,
            string mapName,
            string[] p0Cards,
            string[] p1Cards)
        {
            var sb = new StringBuilder(512);
            FormatFrameJson(
                sb,
                in frame,
                EscapeJsonString(string.IsNullOrEmpty(mapName) ? "Unknown" : mapName),
                FormatStringArrayJson(p0Cards),
                FormatStringArrayJson(p1Cards));
            return sb.ToString();
        }

        private static void FormatFrameJson(
            StringBuilder sb,
            in TraceFrame f,
            string escapedMap,
            string p0CardsJson,
            string p1CardsJson)
        {
            sb.Clear();
            sb.Append("{\"tick\":");
            sb.Append(f.Tick);
            sb.Append(",\"map\":\"");
            sb.Append(escapedMap);
            sb.Append("\",\"p0\":");
            AppendPlayerJson(sb, in f.P0, p0CardsJson);
            sb.Append(",\"p1\":");
            AppendPlayerJson(sb, in f.P1, p1CardsJson);
            sb.Append(",\"bullets\":[");

            int bc = f.BulletCount;
            if (bc > TraceFrame.MaxBullets) bc = TraceFrame.MaxBullets;
            for (int i = 0; i < bc; i++)
            {
                if (i > 0) sb.Append(',');
                BulletSample b = f.GetBullet(i);
                sb.Append("{\"x\":");
                AppendFloat(sb, b.X);
                sb.Append(",\"y\":");
                AppendFloat(sb, b.Y);
                sb.Append(",\"vx\":");
                AppendFloat(sb, b.Vx);
                sb.Append(",\"vy\":");
                AppendFloat(sb, b.Vy);
                sb.Append(",\"dmg\":");
                AppendFloat(sb, b.Dmg);
                sb.Append(",\"size\":");
                AppendFloat(sb, b.Size);
                sb.Append(",\"owner\":");
                sb.Append(b.Owner);
                sb.Append('}');
            }

            sb.Append("]}");
        }

        private static void AppendPlayerJson(StringBuilder sb, in PlayerSample p, string cardsJson)
        {
            sb.Append("{\"x\":");
            AppendFloat(sb, p.X);
            sb.Append(",\"y\":");
            AppendFloat(sb, p.Y);
            sb.Append(",\"vx\":");
            AppendFloat(sb, p.Vx);
            sb.Append(",\"vy\":");
            AppendFloat(sb, p.Vy);
            sb.Append(",\"hp\":");
            AppendFloat(sb, p.Hp);
            sb.Append(",\"maxHp\":");
            AppendFloat(sb, p.MaxHp);
            sb.Append(",\"ammo\":");
            sb.Append(p.Ammo);
            sb.Append(",\"reloading\":");
            sb.Append(p.Reloading ? "true" : "false");
            sb.Append(",\"blockCd\":");
            AppendFloat(sb, p.BlockCd);
            sb.Append(",\"blocking\":");
            sb.Append(p.Blocking ? "true" : "false");
            sb.Append(",\"cards\":");
            sb.Append(cardsJson);
            sb.Append(",\"input\":{\"move_x\":");
            AppendFloat(sb, p.Input.MoveX);
            sb.Append(",\"jump\":");
            sb.Append(p.Input.Jump ? "true" : "false");
            sb.Append(",\"aim_x\":");
            AppendFloat(sb, p.Input.AimX);
            sb.Append(",\"aim_y\":");
            AppendFloat(sb, p.Input.AimY);
            sb.Append(",\"shoot\":");
            sb.Append(p.Input.Shoot ? "true" : "false");
            sb.Append(",\"block\":");
            sb.Append(p.Input.Block ? "true" : "false");
            sb.Append("}}");
        }

        private static void AppendFloat(StringBuilder sb, float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v))
                v = 0f;
            sb.Append(v.ToString("0.###", CultureInfo.InvariantCulture));
        }

        private static string FormatStringArrayJson(string[] items)
        {
            if (items == null || items.Length == 0)
                return "[]";
            var sb = new StringBuilder(64);
            sb.Append('[');
            for (int i = 0; i < items.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"');
                sb.Append(EscapeJsonString(items[i] ?? ""));
                sb.Append('"');
            }
            sb.Append(']');
            return sb.ToString();
        }

        private static string EscapeJsonString(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            bool needsEscape = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"' || c == '\\' || c < 0x20)
                {
                    needsEscape = true;
                    break;
                }
            }
            if (!needsEscape) return s;

            var sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
