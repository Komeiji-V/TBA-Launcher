using System;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace TbaLauncher
{
    /// <summary>
    /// tba-delta-v1 增量补丁应用器（由补丁生成器 dist/release_tools/make_pck_patch.py 生成）。
    ///
    /// 补丁文件格式（契约见 preview-hub/refs/split3-contract.md 4.4）：
    ///   1. 前 4 字节 magic：ASCII "TBA1"；
    ///   2. 之后是标准 gzip（RFC1952）压缩的指令流，解压后按小端解析：
    ///      - 0x01 COPY：uint64 old_offset + uint32 length（length &gt; 0），从旧 PCK 复制；
    ///      - 0x02 LITERAL：uint32 length + length 字节，直接写入新 PCK；
    ///      - 0x00 END（可选；遇到解压流 EOF 也视为结束）。
    ///
    /// 本类只支持 tba-delta-v1；zstd-patch-v1 由调用方直接跳过并回退完整 PCK。
    /// 仅使用 .NET Framework 4.8 自带 API，无第三方依赖；解压/复制/哈希均流式处理，
    /// 不会把整个 PCK 一次性读入内存。
    /// </summary>
    internal static class DeltaPatch
    {
        /// <summary>受支持的补丁算法名（与 Hub 清单 patches[].algorithm 对齐）。</summary>
        public const string Algorithm = "tba-delta-v1";

        /// <summary>补丁文件头 magic 文本。</summary>
        public const string MagicText = "TBA1";

        private const byte OpEnd = 0x00;
        private const byte OpCopy = 0x01;
        private const byte OpLiteral = 0x02;

        // 读写缓冲：指令流与旧/新 PCK 都按块处理，避免大文件整包进内存。
        private const int BufferSize = 128 * 1024;

        /// <summary>
        /// 判断补丁算法是否可由本类应用。
        /// 仅 tba-delta-v1 返回 true（大小写、首尾空白容错）；null/空/zstd-patch-v1 等返回 false。
        /// </summary>
        public static bool CanApply(string algorithm)
        {
            if (string.IsNullOrEmpty(algorithm))
            {
                return false;
            }
            return string.Equals(algorithm.Trim(), Algorithm, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 应用 tba-delta-v1 补丁：把 oldPath 与 patchPath 还原为 outPath。
        ///
        /// 成功返回时 outPath 已通过目标大小与 SHA256 校验并完成原子落位；失败时抛异常，
        /// 不留下半成品，已存在的 outPath 保持原样（异常消息均为中文）。
        ///
        /// 异常类型约定：
        ///   - 参数不合法：ArgumentException；
        ///   - 旧 PCK/补丁不存在：FileNotFoundException；
        ///   - 补丁 magic / gzip / 指令流 / 输出大小 / SHA256 校验失败：InvalidDataException；
        ///   - 文件读写、权限、原子替换失败：IOException。
        /// 调用方捕获 Exception 后回退下载完整 PCK 即可。
        /// </summary>
        public static void Apply(string oldPath, string patchPath, string outPath, long expectedSize, string expectedSha256)
        {
            // ---------- 参数与目标校验（全部在写任何文件之前完成） ----------
            if (string.IsNullOrEmpty(oldPath) || oldPath.Trim().Length == 0)
            {
                throw new ArgumentException("旧 PCK 路径不能为空", "oldPath");
            }
            if (string.IsNullOrEmpty(patchPath) || patchPath.Trim().Length == 0)
            {
                throw new ArgumentException("补丁文件路径不能为空", "patchPath");
            }
            if (string.IsNullOrEmpty(outPath) || outPath.Trim().Length == 0)
            {
                throw new ArgumentException("输出路径不能为空", "outPath");
            }
            if (expectedSize <= 0)
            {
                throw new ArgumentException("目标 PCK 大小必须大于 0", "expectedSize");
            }
            string expectedSha = NormalizeSha256(expectedSha256);

            string oldFull = NormalizePath(oldPath, "旧 PCK");
            string patchFull = NormalizePath(patchPath, "补丁文件");
            string outFull = NormalizePath(outPath, "输出文件");
            if (string.Equals(outFull, patchFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("输出路径不能与补丁文件相同", "outPath");
            }
            if (!File.Exists(oldFull))
            {
                throw new FileNotFoundException("旧 PCK 不存在：" + oldFull, oldFull);
            }
            if (!File.Exists(patchFull))
            {
                throw new FileNotFoundException("补丁文件不存在：" + patchFull, patchFull);
            }
            if (Directory.Exists(outFull))
            {
                throw new IOException("输出路径是一个目录，无法写入文件：" + outFull);
            }

            string outDir = Path.GetDirectoryName(outFull);
            // 临时文件放在输出文件同目录，保证 File.Replace/File.Move 在同一卷内完成原子替换。
            string tmpName = "." + Path.GetFileName(outFull) + ".delta-" + Guid.NewGuid().ToString("N") + ".tmp";
            string tempPath = string.IsNullOrEmpty(outDir) ? tmpName : Path.Combine(outDir, tmpName);
            bool replaced = false;
            try
            {
                try
                {
                    if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
                    {
                        try
                        {
                            Directory.CreateDirectory(outDir);
                        }
                        catch (Exception ex)
                        {
                            if (ex is IOException || ex is UnauthorizedAccessException)
                            {
                                throw new DeltaIoException("创建输出目录失败：" + ex.Message, ex);
                            }
                            throw;
                        }
                    }

                    ApplyToTempFile(oldFull, patchFull, tempPath, expectedSize);

                    // 校验临时输出：大小 + SHA256 必须与目标 PCK 完全一致。
                    long actualSize;
                    try
                    {
                        actualSize = new FileInfo(tempPath).Length;
                    }
                    catch (Exception ex)
                    {
                        if (ex is IOException || ex is UnauthorizedAccessException)
                        {
                            throw new DeltaIoException("读取临时输出文件信息失败：" + ex.Message, ex);
                        }
                        throw;
                    }
                    if (actualSize != expectedSize)
                    {
                        throw new DeltaFormatException("增量补丁还原结果大小与目标不一致：实际 " + actualSize + " 字节，期望 " + expectedSize + " 字节");
                    }
                    string actualSha = ComputeFileSha256(tempPath);
                    if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new DeltaFormatException("增量补丁还原结果 SHA256 与目标不一致：实际 " + actualSha + "，期望 " + expectedSha);
                    }

                    // 原子替换：输出已存在则 File.Replace，否则 File.Move。两者都在同目录内完成。
                    try
                    {
                        if (File.Exists(outFull))
                        {
                            File.Replace(tempPath, outFull, null, true);
                        }
                        else
                        {
                            File.Move(tempPath, outFull);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (ex is IOException || ex is UnauthorizedAccessException)
                        {
                            throw new DeltaIoException("原子替换输出文件失败：" + ex.Message, ex);
                        }
                        throw;
                    }
                    replaced = true;
                }
                catch (DeltaFormatException ex)
                {
                    // 对外统一抛 InvalidDataException（net48 下该类型是 sealed，不能直接继承）。
                    throw new InvalidDataException(ex.Message, ex);
                }
                catch (DeltaIoException)
                {
                    // 已是带中文上下文的 IOException 子类，直接抛给调用方。
                    throw;
                }
                catch (InvalidDataException ex)
                {
                    throw new InvalidDataException("补丁 gzip 数据损坏或截断：" + ex.Message, ex);
                }
                catch (UnauthorizedAccessException ex)
                {
                    throw new IOException("没有权限读写补丁或 PCK 文件：" + ex.Message, ex);
                }
                catch (IOException ex)
                {
                    throw new IOException("增量补丁应用 I/O 失败：" + ex.Message, ex);
                }
            }
            finally
            {
                // 失败时清理临时文件；成功时临时文件已被改名/替换，这里不会误删目标文件。
                if (!replaced)
                {
                    TryDeleteFile(tempPath);
                }
            }
        }

        // ------------------------------------------------------------------
        // 核心：把补丁指令流应用到同目录临时文件
        // ------------------------------------------------------------------
        private static void ApplyToTempFile(string oldFull, string patchFull, string tempPath, long expectedSize)
        {
            FileStream oldStream = null;
            FileStream patchStream = null;
            FileStream outStream = null;
            GZipStream gzip = null;
            try
            {
                oldStream = OpenRead(oldFull, "旧 PCK");
                patchStream = OpenRead(patchFull, "补丁文件");
                long oldLength = oldStream.Length;

                // 校验文件头 magic
                byte[] magic = new byte[4];
                if (!ReadFileExactly(patchStream, magic, 0, 4))
                {
                    throw new DeltaFormatException("补丁文件太短，缺少 TBA1 文件头");
                }
                if (magic[0] != (byte)'T' || magic[1] != (byte)'B' || magic[2] != (byte)'A' || magic[3] != (byte)'1')
                {
                    throw new DeltaFormatException("补丁文件头不是 TBA1，不是 tba-delta-v1 补丁");
                }

                try
                {
                    outStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize);
                }
                catch (Exception ex)
                {
                    if (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        throw new DeltaIoException("创建临时输出文件失败：" + ex.Message, ex);
                    }
                    throw;
                }

                gzip = new GZipStream(patchStream, CompressionMode.Decompress, true);
                GzipReader reader = new GzipReader(gzip);
                byte[] copyBuf = new byte[BufferSize];
                long totalWritten = 0;
                bool ended = false;

                while (!ended)
                {
                    int op = reader.ReadByte();
                    if (op < 0)
                    {
                        // 契约允许省略 END：遇到解压流 EOF 也视为结束。
                        break;
                    }
                    if (op == OpEnd)
                    {
                        // END 之后不允许再有多余的解压数据，尽量严格。
                        int extra = reader.ReadByte();
                        if (extra >= 0)
                        {
                            throw new DeltaFormatException("补丁 END 指令之后仍有多余数据，补丁格式不正确");
                        }
                        ended = true;
                        break;
                    }
                    if (op == OpCopy)
                    {
                        ulong oldOffset = ReadUInt64(reader);
                        uint length = ReadUInt32(reader);
                        if (length == 0)
                        {
                            throw new DeltaFormatException("补丁包含长度为 0 的 COPY 指令");
                        }
                        if (oldOffset > (ulong)long.MaxValue)
                        {
                            throw new DeltaFormatException("补丁 COPY 偏移超出可寻址范围");
                        }
                        long offset = (long)oldOffset;
                        if (offset > oldLength || (long)length > oldLength - offset)
                        {
                            throw new DeltaFormatException("补丁 COPY 超出旧 PCK 范围：offset=" + offset + "，length=" + length + "，旧 PCK 大小=" + oldLength);
                        }
                        if (totalWritten > expectedSize || (long)length > expectedSize - totalWritten)
                        {
                            throw new DeltaFormatException("补丁输出超过目标大小：已写 " + totalWritten + " + COPY " + length + "，期望 " + expectedSize);
                        }
                        CopyFromOld(oldStream, outStream, offset, (long)length, copyBuf);
                        totalWritten += length;
                        continue;
                    }
                    if (op == OpLiteral)
                    {
                        uint length = ReadUInt32(reader);
                        if (length == 0)
                        {
                            throw new DeltaFormatException("补丁包含长度为 0 的 LITERAL 指令");
                        }
                        if (totalWritten > expectedSize || (long)length > expectedSize - totalWritten)
                        {
                            throw new DeltaFormatException("补丁输出超过目标大小：已写 " + totalWritten + " + LITERAL " + length + "，期望 " + expectedSize);
                        }
                        long remaining = length;
                        while (remaining > 0)
                        {
                            int want = (int)Math.Min(remaining, (long)copyBuf.Length);
                            int n = reader.ReadSome(copyBuf, 0, want);
                            if (n <= 0)
                            {
                                throw new DeltaFormatException("补丁 LITERAL 数据不完整：还差 " + remaining + " 字节");
                            }
                            WriteOutput(outStream, copyBuf, 0, n);
                            remaining -= n;
                        }
                        totalWritten += length;
                        continue;
                    }
                    throw new DeltaFormatException("补丁包含未知指令：0x" + op.ToString("X2"));
                }

                try
                {
                    outStream.Flush();
                }
                catch (Exception ex)
                {
                    if (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        throw new DeltaIoException("刷新临时输出文件失败：" + ex.Message, ex);
                    }
                    throw;
                }

                if (totalWritten != expectedSize)
                {
                    throw new DeltaFormatException("补丁输出大小与目标不一致：实际 " + totalWritten + " 字节，期望 " + expectedSize + " 字节（指令流可能不完整）");
                }
            }
            catch (DeltaFormatException)
            {
                throw;
            }
            catch (DeltaIoException)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                // GZipStream 自身抛出的损坏/截断错误，统一中文化。
                throw new DeltaFormatException("补丁 gzip 数据损坏或截断：" + ex.Message, ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new DeltaIoException("没有权限读写补丁或 PCK 文件：" + ex.Message, ex);
            }
            catch (IOException ex)
            {
                throw new DeltaIoException("增量补丁应用 I/O 失败：" + ex.Message, ex);
            }
            finally
            {
                // 关闭顺序：先 gzip，再输出流、补丁流、旧 PCK 流。
                // 注意：finally 中抛出的异常不会被上面的 catch 捕获，这里不抛新异常；
                // gzip 尾部损坏由指令流读取时的额外读取 + 输出 SHA256 校验兜底。
                DisposeQuietly(gzip);
                DisposeQuietly(outStream);
                DisposeQuietly(patchStream);
                DisposeQuietly(oldStream);
            }
        }

        // ------------------------------------------------------------------
        // 流式复制与哈希
        // ------------------------------------------------------------------
        private static void CopyFromOld(FileStream oldStream, FileStream outStream, long offset, long length, byte[] buf)
        {
            try
            {
                oldStream.Seek(offset, SeekOrigin.Begin);
            }
            catch (Exception ex)
            {
                if (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new DeltaIoException("定位旧 PCK 读取位置失败：" + ex.Message, ex);
                }
                throw;
            }
            long remaining = length;
            while (remaining > 0)
            {
                int want = (int)Math.Min(remaining, (long)buf.Length);
                int n;
                try
                {
                    n = oldStream.Read(buf, 0, want);
                }
                catch (Exception ex)
                {
                    if (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        throw new DeltaIoException("读取旧 PCK 失败：" + ex.Message, ex);
                    }
                    throw;
                }
                if (n <= 0)
                {
                    throw new DeltaFormatException("补丁 COPY 超出旧 PCK 范围：offset=" + offset + "，length=" + length);
                }
                WriteOutput(outStream, buf, 0, n);
                remaining -= n;
            }
        }

        private static void WriteOutput(FileStream outStream, byte[] buf, int offset, int count)
        {
            try
            {
                outStream.Write(buf, offset, count);
            }
            catch (Exception ex)
            {
                if (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new DeltaIoException("写入临时输出文件失败：" + ex.Message, ex);
                }
                throw;
            }
        }

        private static string ComputeFileSha256(string path)
        {
            try
            {
                using (SHA256 sha = SHA256.Create())
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize))
                {
                    byte[] hash = sha.ComputeHash(fs);
                    StringBuilder sb = new StringBuilder(hash.Length * 2);
                    for (int i = 0; i < hash.Length; i++)
                    {
                        sb.Append(hash[i].ToString("x2"));
                    }
                    return sb.ToString();
                }
            }
            catch (Exception ex)
            {
                if (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new DeltaIoException("计算输出文件 SHA256 失败：" + ex.Message, ex);
                }
                throw;
            }
        }

        // ------------------------------------------------------------------
        // 辅助方法
        // ------------------------------------------------------------------
        private static string NormalizeSha256(string value)
        {
            string s = (value ?? "").Trim();
            if (s.Length != 64)
            {
                throw new ArgumentException("目标 SHA256 必须是 64 位十六进制字符串", "expectedSha256");
            }
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex)
                {
                    throw new ArgumentException("目标 SHA256 必须是 64 位十六进制字符串", "expectedSha256");
                }
            }
            return s.ToLowerInvariant();
        }

        private static string NormalizePath(string path, string label)
        {
            try
            {
                return Path.GetFullPath(path.Trim());
            }
            catch (Exception ex)
            {
                if (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException || ex is SecurityException)
                {
                    throw new ArgumentException(label + "路径不合法：" + ex.Message, "path", ex);
                }
                throw;
            }
        }

        private static FileStream OpenRead(string path, string label)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize);
            }
            catch (FileNotFoundException ex)
            {
                throw new FileNotFoundException(label + "不存在：" + path, path, ex);
            }
            catch (DirectoryNotFoundException ex)
            {
                throw new FileNotFoundException(label + "路径所在目录不存在：" + path, path, ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new DeltaIoException("没有权限读取" + label + "：" + path, ex);
            }
            catch (IOException ex)
            {
                throw new DeltaIoException("打开" + label + "失败：" + path + "（" + ex.Message + "）", ex);
            }
        }

        private static bool ReadFileExactly(Stream stream, byte[] buf, int offset, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n;
                try
                {
                    n = stream.Read(buf, offset + read, count - read);
                }
                catch (Exception ex)
                {
                    if (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        throw new DeltaIoException("读取补丁文件失败：" + ex.Message, ex);
                    }
                    throw;
                }
                if (n <= 0)
                {
                    return false;
                }
                read += n;
            }
            return true;
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // 清理临时文件失败不覆盖原始异常。
            }
        }

        private static void DisposeQuietly(IDisposable disposable)
        {
            if (disposable == null)
            {
                return;
            }
            try
            {
                disposable.Dispose();
            }
            catch
            {
                // 清理阶段吞掉二次异常，避免覆盖主流程的错误。
            }
        }

        // ------------------------------------------------------------------
        // 小端读取与指令流缓冲
        // ------------------------------------------------------------------
        private static uint ReadUInt32(GzipReader reader)
        {
            uint v = 0;
            for (int i = 0; i < 4; i++)
            {
                int b = reader.ReadByte();
                if (b < 0)
                {
                    throw new DeltaFormatException("补丁指令流不完整：读取 uint32 时遇到 EOF");
                }
                v |= ((uint)b) << (8 * i);
            }
            return v;
        }

        private static ulong ReadUInt64(GzipReader reader)
        {
            ulong v = 0;
            for (int i = 0; i < 8; i++)
            {
                int b = reader.ReadByte();
                if (b < 0)
                {
                    throw new DeltaFormatException("补丁指令流不完整：读取 uint64 时遇到 EOF");
                }
                v |= ((ulong)b) << (8 * i);
            }
            return v;
        }

        /// <summary>解压指令流上的小块缓冲读取器（只使用 .NET Framework 4.8 自带 API）。</summary>
        private sealed class GzipReader
        {
            private readonly Stream _stream;
            private readonly byte[] _buf = new byte[BufferSize];
            private int _pos;
            private int _len;

            public GzipReader(Stream stream)
            {
                _stream = stream;
            }

            public int ReadByte()
            {
                if (_pos >= _len)
                {
                    Fill();
                    if (_len == 0)
                    {
                        return -1;
                    }
                }
                return _buf[_pos++];
            }

            /// <summary>读取最多 count 字节；返回 0 表示解压流已结束。</summary>
            public int ReadSome(byte[] dst, int offset, int count)
            {
                if (count <= 0)
                {
                    return 0;
                }
                if (_pos >= _len)
                {
                    Fill();
                    if (_len == 0)
                    {
                        return 0;
                    }
                }
                int avail = _len - _pos;
                int n = avail < count ? avail : count;
                Buffer.BlockCopy(_buf, _pos, dst, offset, n);
                _pos += n;
                return n;
            }

            private void Fill()
            {
                _pos = 0;
                _len = 0;
                int n;
                try
                {
                    n = _stream.Read(_buf, 0, _buf.Length);
                }
                catch (InvalidDataException ex)
                {
                    throw new DeltaFormatException("补丁 gzip 数据损坏：" + ex.Message, ex);
                }
                catch (IOException ex)
                {
                    throw new DeltaIoException("读取补丁文件失败：" + ex.Message, ex);
                }
                _len = n > 0 ? n : 0;
            }
        }

        // 内部异常类型（只在 Apply 内部流转；对外由 Apply 统一转换为公共异常）：
        // - 注意 net48 的 System.IO.InvalidDataException 是 sealed，不能作为基类；
        //   因此 DeltaFormatException 继承 Exception，在 Apply 边界转成 InvalidDataException。
        // - DeltaIoException 继承 IOException，可直接作为公共 IOException 抛出。
        private sealed class DeltaFormatException : Exception
        {
            public DeltaFormatException(string message) : base(message) { }
            public DeltaFormatException(string message, Exception inner) : base(message, inner) { }
        }

        private sealed class DeltaIoException : IOException
        {
            public DeltaIoException(string message, Exception inner) : base(message, inner) { }
        }
    }
}
