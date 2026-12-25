using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SuperFind
{
    struct Entry
    {
        public string Name;
        public ulong Id;
        public uint Attr;
        public bool Descend;   // thư mục thật (không phải junction/symlink)
        public bool IsDir { get { return (Attr & 0x10) != 0; } }
    }

    enum EnumStatus { Ok, NotFound, Failed }

    struct JournalInfo { public ulong Id; public long First, Next; }

    // Mọi lời gọi hệ thống để ĐỌC đĩa. Không có hàm nào ghi hay xoá dữ liệu của người dùng.
    static unsafe class Native
    {
        const uint OPEN_EXISTING = 3, BACKUP_SEMANTICS = 0x02000000;

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int cls, byte* buf, int len);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, byte* buf);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inb, int inLen, byte[] outb, int outLen, out int ret, IntPtr ov);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool SetThreadErrorMode(uint mode, out uint old);

        [DllImport("advapi32", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);
        [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool LookupPrivilegeValueW(string sys, string name, out long luid);
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct TokenPriv { public int Count; public long Luid; public int Attr; }
        [DllImport("advapi32", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPriv st, int len, IntPtr prev, IntPtr ret);
        [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);

        // Quyền "Backup" cho phép tiến trình quản trị liệt kê cả thư mục bị chặn. Chỉ dùng để đọc tên.
        public static bool EnableBackupPrivilege()
        {
            IntPtr tok;
            if (!OpenProcessToken(GetCurrentProcess(), 0x28, out tok)) return false;
            try
            {
                TokenPriv tp = new TokenPriv();
                tp.Count = 1; tp.Attr = 2;
                if (!LookupPrivilegeValueW(null, "SeBackupPrivilege", out tp.Luid)) return false;
                return AdjustTokenPrivileges(tok, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
            }
            finally { CloseHandle(tok); }
        }

        static string Long(string path) { return path.StartsWith(@"\\") ? path : @"\\?\" + path; }

        public static void QuietErrors() { uint o; SetThreadErrorMode(1, out o); }

        // expect/serial khác 0: chỉ chấp nhận nếu đường dẫn vẫn trỏ đúng thư mục đó (chưa bị thay bằng thư mục hay junction khác)
        public static EnumStatus EnumDir(string path, List<Entry> list, byte[] buffer, ulong expect = 0, uint serial = 0)
        {
            list.Clear();
            using (SafeFileHandle h = CreateFileW(Long(path), 0x100001, 7, IntPtr.Zero, OPEN_EXISTING, BACKUP_SEMANTICS, IntPtr.Zero))
            {
                if (h.IsInvalid)
                {
                    int e = Marshal.GetLastWin32Error();
                    return e == 2 || e == 3 ? EnumStatus.NotFound : EnumStatus.Failed;
                }
                if (expect != 0)
                {
                    byte* inf = stackalloc byte[52];
                    if (!GetFileInformationByHandle(h, inf)) return EnumStatus.Failed;
                    ulong id = ((ulong)*(uint*)(inf + 44) << 32) | *(uint*)(inf + 48);
                    if (id != expect || *(uint*)(inf + 28) != serial) return EnumStatus.NotFound;
                }
                int cls = 10; // FileIdBothDirectoryInfo
                fixed (byte* b = buffer)
                {
                    bool first = true;
                    while (true)
                    {
                        if (!GetFileInformationByHandleEx(h, cls, b, buffer.Length))
                        {
                            int e = Marshal.GetLastWin32Error();
                            if (e == 18) return EnumStatus.Ok;
                            if (first && cls == 10 && (e == 87 || e == 50 || e == 1)) { cls = 14; continue; } // FAT/exFAT
                            if (first && e == 2) return EnumStatus.Ok;
                            return EnumStatus.Failed;
                        }
                        first = false;
                        byte* p = b;
                        while (true)
                        {
                            int next = *(int*)p;
                            uint attr = *(uint*)(p + 56);
                            int nl = *(int*)(p + 60) / 2;
                            uint tag = *(uint*)(p + 64);
                            char* n = (char*)(p + (cls == 10 ? 104 : 68));
                            if (!(n[0] == '.' && (nl == 1 || (nl == 2 && n[1] == '.'))))
                            {
                                Entry en = new Entry();
                                en.Name = new string(n, 0, nl);
                                en.Attr = attr;
                                en.Id = cls == 10 ? *(ulong*)(p + 96) : 0;
                                bool link = (attr & 0x400) != 0 && (tag == 0xA0000003 || tag == 0xA000000C);
                                en.Descend = (attr & 0x10) != 0 && !link;
                                list.Add(en);
                            }
                            if (next == 0) break;
                            p += next;
                        }
                    }
                }
            }
        }

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool GetFileAttributesExW(string name, int level, byte* data);

        // 0 = đọc được, nếu không thì là mã lỗi Windows
        public static int Stat(string path, out long size, out System.DateTime time)
        {
            size = 0; time = System.DateTime.MinValue;
            byte* d = stackalloc byte[36];
            if (!GetFileAttributesExW(Long(path), 0, d)) return Marshal.GetLastWin32Error();
            size = ((long)*(uint*)(d + 28) << 32) | *(uint*)(d + 32);
            long t = ((long)*(uint*)(d + 24) << 32) | *(uint*)(d + 20);
            if (t > 0 && t < 2650467743999999999) time = System.DateTime.FromFileTime(t);
            return 0;
        }

        public static bool RootId(string root, out ulong id)
        {
            id = 0;
            using (SafeFileHandle h = CreateFileW(root, 0x80, 7, IntPtr.Zero, OPEN_EXISTING, BACKUP_SEMANTICS, IntPtr.Zero))
            {
                if (h.IsInvalid) return false;
                byte* b = stackalloc byte[52];
                if (!GetFileInformationByHandle(h, b)) return false;
                id = ((ulong)*(uint*)(b + 44) << 32) | *(uint*)(b + 48);
                return true;
            }
        }

        public static SafeFileHandle OpenRoot(string root)
        {
            return CreateFileW(root, 0x20, 7, IntPtr.Zero, OPEN_EXISTING, BACKUP_SEMANTICS, IntPtr.Zero);
        }

        public static bool QueryJournal(SafeFileHandle h, out JournalInfo ji)
        {
            ji = new JournalInfo();
            if (h.IsInvalid) return false;
            byte[] o = new byte[80]; int r;
            if (!DeviceIoControl(h, 0x900f4, null, 0, o, o.Length, out r, IntPtr.Zero)) return false;
            ji.Id = BitConverter.ToUInt64(o, 0);
            ji.First = BitConverter.ToInt64(o, 8);
            ji.Next = BitConverter.ToInt64(o, 16);
            return true;
        }

        // FSCTL_READ_UNPRIVILEGED_USN_JOURNAL: đọc nhật ký thay đổi NTFS không cần quyền quản trị.
        // Windows ẩn tên file trong đó, nhưng ta chỉ cần biết thư mục cha nào vừa đổi.
        public static bool ReadJournal(SafeFileHandle h, ulong id, ref long usn, HashSet<ulong> parents, byte[] buf)
        {
            const uint Mask = 0x100 | 0x200 | 0x1000 | 0x2000 | 0x10000; // tạo, xoá, đổi tên cũ/mới, hard link
            byte[] inb = new byte[40];
            BitConverter.GetBytes(Mask).CopyTo(inb, 8);
            BitConverter.GetBytes(id).CopyTo(inb, 32);
            while (true)
            {
                BitConverter.GetBytes(usn).CopyTo(inb, 0);
                int r;
                if (!DeviceIoControl(h, 0x903ab, inb, inb.Length, buf, buf.Length, out r, IntPtr.Zero)) return false;
                if (r < 8) return true;
                long next = BitConverter.ToInt64(buf, 0);
                int off = 8;
                while (off + 60 <= r)
                {
                    int len = BitConverter.ToInt32(buf, off);
                    if (len < 60) break;
                    if (BitConverter.ToUInt16(buf, off + 4) == 2) parents.Add(BitConverter.ToUInt64(buf, off + 16));
                    off += len;
                }
                if (next <= usn) return true;
                usn = next;
            }
        }
    }
}
