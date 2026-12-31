using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LoadView
{
    // What BUILTIN\Users may do in one of the helper's folders.
    internal enum UsersAccess
    {
        None,          // nothing at all: stage\, which only elevated code touches
        ReadExecute,   // read + run: the exe copy, the sensor library, the ProgramData root and out\
        AddFiles       // in\: list it and create files in it - never a subfolder, nothing on the folder
                       // itself; each file belongs to whoever made it (CREATOR OWNER), not to all users
    }

    // How a folder of ours turned out (see Prepare).
    internal enum FolderResult { Ok, NotOurs, Failed }

    // Directory ACL plumbing for the helper's folders, %ProgramFiles%\LoadView and
    // %ProgramData%\LoadView. The rules:
    //
    //  * The helper runs as SYSTEM, so it must never execute or load code from - nor write into - a
    //    directory a non-admin can write; and nothing elevated ever deletes, renames or re-ACLs by
    //    path anywhere a non-admin can make entries. A junction swapped in between the check and the
    //    act would turn that delete or ACL change into one on any folder of the attacker's choosing -
    //    a known route from a standard account to SYSTEM. (4.1.2 had exactly that: setup deleted the
    //    whole ProgramData tree by path while in\ let every user make folders in it.)
    //  * A standard user CAN create folders under C:\ProgramData (its ACL grants Users (CI)(WD,AD) and
    //    gives CREATOR OWNER full control on what they create), so a folder that already exists and is
    //    not owned and writable by administrators alone is not ours. It is never wiped, re-ACLed or
    //    taken over: the setup stops and says so, and the user deletes it as an administrator.
    //  * A folder of ours is created with its final security descriptor in one call - there is no
    //    moment in which it carries the inherited permissions of C:\ProgramData.
    //  * in\ is the one folder users write. They may create files in it, never folders, so nothing in
    //    it can redirect anywhere; a file there is its maker's alone; and the SYSTEM helper never
    //    writes, deletes or re-ACLs anything in it - it only looks at a file's metadata, by a handle
    //    that does not follow links (see ProbeFile).
    //
    // Permissions are judged from the raw security descriptor, as Windows stores it: .NET's own view
    // of an ACL leaves out entry types it does not know (callback entries, for one), and an entry it
    // cannot see is one it cannot judge.
    internal static class SecureDir
    {
        // Rights that let a principal tamper with content: write it, delete it, or re-ACL it, and the
        // generic rights that include those. (CreateFiles/CreateDirectories are the same bits as
        // WriteData/AppendData.)
        private const int GenericAll = 0x10000000, GenericWrite = 0x40000000;
        private const int Tamper =
            (int)(FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
                | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions
                | FileSystemRights.TakeOwnership)
            | GenericAll | GenericWrite;

        // in\, the folder itself, for Users: list it, read its attributes and permissions, add files.
        internal const FileSystemRights InFolderRights =
            FileSystemRights.ReadAndExecute | FileSystemRights.CreateFiles | FileSystemRights.Synchronize;
        // in\, the files in it (inherit-only), for their creator: everything a file's owner needs,
        // except changing who controls it.
        internal const FileSystemRights InFileRights = FileSystemRights.Modify | FileSystemRights.Synchronize;

        // NT SERVICE\TrustedInstaller — present on Program Files by default; not a weakness.
        private const string TrustedInstallerSid =
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
        private static readonly SecurityIdentifier CreatorOwner = new SecurityIdentifier("S-1-3-0");

        private static SecurityIdentifier Sid(WellKnownSidType t)
        {
            return new SecurityIdentifier(t, null);
        }

        // A junction, symbolic link or other reparse point (an app-execution alias, a cloud
        // placeholder) where our folder or file should be would redirect what the elevated code does
        // there, so treat one as hostile. For files and folders alike. Fails closed: if we cannot
        // tell, say yes.
        public static bool IsReparsePoint(string path) { return IsReparsePointQuiet(path, null); }

        private static bool IsReparsePointQuiet(string path, StringBuilder notes)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (FileNotFoundException) { return false; }        // nothing there to redirect
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception ex)
            {
                Say(notes, "reparse check failed for " + path + ": " + ex.Message);
                return true;
            }
        }

        // Something - a folder, a file, a link - goes by this name.
        public static bool Exists(string path)
        {
            try
            {
                File.GetAttributes(path);
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch { return true; }   // cannot tell: assume something is in the way
        }

        // ---- making a folder ----

        // The whole security descriptor of one of our folders: owned by Administrators, a protected
        // DACL (nothing inherited), SYSTEM and Administrators full control, and Users as `users` says.
        internal static DirectorySecurity Descriptor(UsersAccess users)
        {
            DirectorySecurity ds = new DirectorySecurity();
            ds.SetAccessRuleProtection(true, false);
            ds.SetOwner(Sid(WellKnownSidType.BuiltinAdministratorsSid));
            Allow(ds, Sid(WellKnownSidType.LocalSystemSid), FileSystemRights.FullControl,
                InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit, PropagationFlags.None);
            Allow(ds, Sid(WellKnownSidType.BuiltinAdministratorsSid), FileSystemRights.FullControl,
                InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit, PropagationFlags.None);
            if (users == UsersAccess.ReadExecute)
                Allow(ds, Sid(WellKnownSidType.BuiltinUsersSid), FileSystemRights.ReadAndExecute,
                    InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit, PropagationFlags.None);
            else if (users == UsersAccess.AddFiles)
            {
                // The folder itself only (no inheritance): list and add files. Not AppendData, which
                // on a folder is "create subfolders", and not DeleteSubdirectoriesAndFiles.
                Allow(ds, Sid(WellKnownSidType.BuiltinUsersSid), InFolderRights, InheritanceFlags.None, PropagationFlags.None);
                // Files only, never this folder: their maker may change and delete them - nobody else,
                // so one user's LoadView cannot remove or rewrite another's heartbeat.
                Allow(ds, CreatorOwner, InFileRights, InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly);
            }
            // UsersAccess.None: no ACE at all, so nothing unprivileged can even read the folder.
            return ds;
        }

        private static void Allow(DirectorySecurity ds, SecurityIdentifier who, FileSystemRights rights,
            InheritanceFlags inherit, PropagationFlags prop)
        {
            ds.AddAccessRule(new FileSystemAccessRule(who, rights, inherit, prop, AccessControlType.Allow));
        }

        // Makes a folder that does not exist yet, with its final descriptor from the start, and checks
        // the result: if somebody made the folder first, CreateDirectory leaves theirs as it was, and
        // the check is what notices. Must run elevated (only an administrator may make Administrators
        // the owner). False on any doubt.
        public static bool Create(string path, UsersAccess users, StringBuilder notes)
        {
            try
            {
                Directory.CreateDirectory(path, Descriptor(users));
            }
            catch (Exception ex)
            {
                Say(notes, "could not create " + path + ": " + ex.Message);
                return false;
            }
            return users == UsersAccess.AddFiles ? IsInFolder(path, notes) : IsAdminOnly(path, notes);
        }

        // One of our folders, the way the setup wants it: made when it is missing, kept when it is
        // ours, and refused - left exactly as it is - when it is anything else.
        public static FolderResult Prepare(string path, UsersAccess users, StringBuilder notes)
        {
            if (!Exists(path))
                return Create(path, users, notes) ? FolderResult.Ok : FolderResult.Failed;
            bool ours = Directory.Exists(path)
                && (users == UsersAccess.AddFiles ? IsInFolder(path, notes) : IsAdminOnly(path, notes));
            if (ours) return FolderResult.Ok;
            Say(notes, path + " exists and is not LoadView's own: left as it is");
            return FolderResult.NotOurs;
        }

        // ---- checking a folder ----

        // True when nothing outside SYSTEM / Administrators / TrustedInstaller can modify this
        // directory, or anything created in it from now on. The SYSTEM helper checks its own folder
        // and lib\ before loading any assembly, so a mis-provisioned install fails closed instead of
        // loading whatever it happens to find.
        //
        // The OWNER is checked as well as the DACL, and that is not belt-and-braces: an owner
        // implicitly holds WRITE_DAC, so a directory owned by a non-admin can have a perfectly
        // admin-only DACL right up to the moment its owner rewrites it. Inheritable entries count
        // too: one that gives Users write access to new files would make every file put there theirs.
        public static bool IsAdminOnly(string path) { return IsAdminOnly(path, null); }

        // notes: report into this buffer rather than helper.log, for checks made before the log's own
        // folder is known to be safe to write.
        public static bool IsAdminOnly(string path, StringBuilder notes)
        {
            RawSecurityDescriptor sd = ReadFolder(path, notes);
            return sd != null && CheckAdminOnly(sd, path, notes);
        }

        internal static bool CheckAdminOnly(DirectorySecurity ds, string path, StringBuilder notes)
        {
            return CheckAdminOnly(new RawSecurityDescriptor(ds.GetSecurityDescriptorBinaryForm(), 0), path, notes);
        }

        internal static bool CheckAdminOnly(RawSecurityDescriptor sd, string path, StringBuilder notes)
        {
            if (!OwnerTrusted(sd, path, notes)) return false;
            if (sd.DiscretionaryAcl == null) { Say(notes, "acl: " + path + " has no DACL (everyone may do anything)"); return false; }
            foreach (GenericAce ace in sd.DiscretionaryAcl)
            {
                string bad = Untrusted(ace);
                if (bad == null) continue;
                CommonAce c = ace as CommonAce;
                if (c == null || c.IsCallback) { Say(notes, "acl: " + path + " has an entry of a kind not accepted here (" + bad + ")"); return false; }
                // CREATOR OWNER on files and folders to come: they belong to whoever may create them,
                // which the other entries keep to administrators.
                if (c.SecurityIdentifier.Equals(CreatorOwner)) continue;
                if ((c.AccessMask & Tamper) == 0) continue;
                Say(notes, "acl: " + path + " is writable by " + c.SecurityIdentifier.Value);
                return false;
            }
            return true;
        }

        // in\, exactly as Create makes it: admin-owned, a protected DACL, and for anyone else at most
        // "list and add files" on the folder itself, and for CREATOR OWNER "modify" on files to come -
        // never create-subfolder, delete-child or re-ACL on the folder, and nothing that reaches
        // subfolders. The in\ LoadView 4.1.2 and older made (Users: Modify on everything) fails this.
        public static bool IsInFolder(string path, StringBuilder notes)
        {
            RawSecurityDescriptor sd = ReadFolder(path, notes);
            return sd != null && CheckInFolder(sd, path, notes);
        }

        internal static bool CheckInFolder(DirectorySecurity ds, string path, StringBuilder notes)
        {
            return CheckInFolder(new RawSecurityDescriptor(ds.GetSecurityDescriptorBinaryForm(), 0), path, notes);
        }

        internal static bool CheckInFolder(RawSecurityDescriptor sd, string path, StringBuilder notes)
        {
            if (!OwnerTrusted(sd, path, notes)) return false;
            if ((sd.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0)
            { Say(notes, "acl: " + path + " inherits permissions"); return false; }
            if (sd.DiscretionaryAcl == null) { Say(notes, "acl: " + path + " has no DACL"); return false; }
            foreach (GenericAce ace in sd.DiscretionaryAcl)
            {
                string bad = Untrusted(ace);
                if (bad == null) continue;
                CommonAce c = ace as CommonAce;
                bool ok = false;
                if (c != null && !c.IsCallback && (c.AccessMask & (GenericAll | GenericWrite)) == 0)
                {
                    bool inheritOnly = (c.PropagationFlags & PropagationFlags.InheritOnly) != 0;
                    bool toFolders = (c.InheritanceFlags & InheritanceFlags.ContainerInherit) != 0;
                    bool toFiles = (c.InheritanceFlags & InheritanceFlags.ObjectInherit) != 0;
                    if (toFolders) ok = false;                                   // there are to be no subfolders
                    else if (inheritOnly)                                        // files to come: their maker's
                        ok = toFiles && c.SecurityIdentifier.Equals(CreatorOwner)
                             && (c.AccessMask & ~(int)InFileRights) == 0;
                    else                                                         // the folder itself
                        ok = !toFiles && (c.AccessMask & ~(int)InFolderRights) == 0;
                }
                if (!ok)
                {
                    Say(notes, "acl: " + path + " gives more than adding files (" + bad + ")");
                    return false;
                }
            }
            return true;
        }

        // An allowing entry for someone other than SYSTEM, Administrators or TrustedInstaller - or one
        // of a kind that cannot be judged (callback, object, compound, unknown): what it is, for the
        // note. Null for entries that grant nothing worrying (denies, audits) or grant only the trusted.
        private static string Untrusted(GenericAce ace)
        {
            QualifiedAce q = ace as QualifiedAce;
            if (q != null)
            {
                if (q.AceQualifier != AceQualifier.AccessAllowed) return null;   // denies, audits
                CommonAce c = ace as CommonAce;
                if (c != null && !c.IsCallback && Trusted(c.SecurityIdentifier)) return null;
                return q.SecurityIdentifier.Value + " 0x" + q.AccessMask.ToString("X8")
                    + (q.IsCallback ? " callback" : "") + (c == null ? " object" : "");
            }
            // Compound and unknown entries: no telling what they grant.
            return ace.AceType.ToString();
        }

        // A folder's owner and DACL, read through one handle opened on the name itself - a junction or
        // symbolic link is opened as itself, and refused - so what is judged is the object the name
        // stood for at that moment. (Looking at its attributes and then at its permissions by path,
        // two lookups, let a folder be swapped for a junction in between: C:\ProgramData\LoadView sits
        // where every user may make and rename entries of their own.) A folder that passes is owned by
        // administrators and no user may delete or rename it, so its name keeps leading to it. Null for
        // anything that is not a plain folder, and on any failure.
        private static RawSecurityDescriptor ReadFolder(string path, StringBuilder notes)
        {
            try
            {
                using (SafeFileHandle h = CreateFile(path, ReadControl | FileReadAttributes, ShareAll, IntPtr.Zero,
                    OpenExisting, FlagOpenReparsePoint | FlagBackupSemantics, IntPtr.Zero))
                {
                    if (h.IsInvalid)
                    {
                        int e = Marshal.GetLastWin32Error();
                        if (e != 2 && e != 3) Say(notes, "acl check " + path + ": cannot open it (error " + e + ")");
                        return null;
                    }
                    ByHandleInfo info;
                    if (!GetFileInformationByHandle(h, out info))
                    { Say(notes, "acl check " + path + ": unreadable (error " + Marshal.GetLastWin32Error() + ")"); return null; }
                    if ((info.Attributes & AttrReparsePoint) != 0) { Say(notes, "acl: " + path + " is a reparse point"); return null; }
                    if ((info.Attributes & AttrDirectory) == 0) { Say(notes, "acl: " + path + " is not a folder"); return null; }
                    IntPtr owner, dacl, sd;
                    int rc = GetSecurityInfo(h, SeFileObject, OwnerSecurityInformation | DaclSecurityInformation,
                        out owner, IntPtr.Zero, out dacl, IntPtr.Zero, out sd);
                    if (rc != 0) { Say(notes, "acl check " + path + " failed (error " + rc + ")"); return null; }
                    try
                    {
                        byte[] buf = new byte[GetSecurityDescriptorLength(sd)];
                        Marshal.Copy(sd, buf, 0, buf.Length);
                        return new RawSecurityDescriptor(buf, 0);
                    }
                    finally { LocalFree(sd); }
                }
            }
            catch (Exception ex)
            {
                Say(notes, "acl check " + path + " failed: " + ex.Message);
                return null;
            }
        }

        [DllImport("advapi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetSecurityInfo(SafeFileHandle handle, int objectType, int securityInfo,
            out IntPtr owner, IntPtr group, out IntPtr dacl, IntPtr sacl, out IntPtr securityDescriptor);
        [DllImport("advapi32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetSecurityDescriptorLength(IntPtr securityDescriptor);
        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr LocalFree(IntPtr p);

        private const int OwnerSecurityInformation = 1, DaclSecurityInformation = 4, SeFileObject = 1;
        private const uint ReadControl = 0x00020000;

        private static bool OwnerTrusted(RawSecurityDescriptor sd, string path, StringBuilder notes)
        {
            SecurityIdentifier owner = sd.Owner;
            if (owner != null && Trusted(owner)) return true;
            Say(notes, "acl: " + path + " is owned by " + (owner == null ? "(nobody)" : owner.Value)
                + " -> can be re-ACLed at will");
            return false;
        }

        private static bool Trusted(SecurityIdentifier sid)
        {
            try
            {
                if (sid.IsWellKnown(WellKnownSidType.LocalSystemSid)) return true;
                if (sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) return true;
            }
            catch { }
            return sid.Value == TrustedInstallerSid;
        }

        // ---- by handle: never following a link ----

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr sa,
            uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h, out ByHandleInfo info);
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, IntPtr buffer, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle h, int infoClass, IntPtr buffer, int size);
        [DllImport("ntdll.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int NtCreateFile(out SafeFileHandle handle, uint access, ref ObjectAttributes attributes,
            out IoStatusBlock status, IntPtr allocationSize, uint fileAttributes, uint share, uint disposition,
            uint options, IntPtr eaBuffer, uint eaLength);

        // BY_HANDLE_FILE_INFORMATION: its FILETIMEs sit on 4-byte boundaries, hence Pack = 4.
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct ByHandleInfo
        {
            public uint Attributes;
            public long CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ObjectAttributes
        {
            public int Length;
            public IntPtr RootDirectory;
            public IntPtr ObjectName;          // UNICODE_STRING*
            public uint Attributes;
            public IntPtr SecurityDescriptor;
            public IntPtr SecurityQualityOfService;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UnicodeString
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoStatusBlock
        {
            public IntPtr Status;
            public IntPtr Information;
        }

        private const uint Delete = 0x00010000, Synchronize = 0x00100000;
        private const uint FileListDirectory = 0x0001, FileReadAttributes = 0x0080;
        private const uint ShareAll = 7, OpenExisting = 3;
        private const uint FlagOpenReparsePoint = 0x00200000, FlagBackupSemantics = 0x02000000;
        // NtCreateFile
        private const uint FileOpen = 1;
        private const uint OptSynchronousIoNonAlert = 0x00000020, OptOpenForBackupIntent = 0x00004000,
                           OptOpenReparsePoint = 0x00200000;
        private const uint ObjCaseInsensitive = 0x40;
        // FILE_INFO_BY_HANDLE_CLASS
        private const int FileRenameInfo = 3, FileDispositionInfo = 4, FileFullDirectoryInfo = 14,
                          FileDispositionInfoEx = 21;
        private const int DispositionDelete = 0x1, DispositionPosix = 0x2, DispositionIgnoreReadOnly = 0x10;
        private const uint AttrDirectory = 0x10, AttrReparsePoint = 0x400;

        // A tree to delete is never followed deeper than this or wider than that: whoever filled it is
        // not owed an unbounded walk by an elevated process.
        private const int MaxDepth = 16, MaxEntries = 10000;

        // The last-write time of a plain file, read from its metadata alone (never its content) by a
        // handle that does not follow a link: false when there is no such file, or it is a folder or a
        // reparse point. For the SYSTEM helper's look at the heartbeat and the request files in in\.
        public static bool ProbeFile(string path, out long lastWrite)
        {
            lastWrite = -1;
            try
            {
                using (SafeFileHandle h = CreateFile(path, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting,
                    FlagOpenReparsePoint | FlagBackupSemantics, IntPtr.Zero))
                {
                    if (h.IsInvalid) return false;
                    ByHandleInfo info;
                    if (!GetFileInformationByHandle(h, out info)) return false;
                    if ((info.Attributes & (AttrReparsePoint | AttrDirectory)) != 0) return false;
                    lastWrite = Math.Max(0, info.LastWriteTime);
                    return true;
                }
            }
            catch { return false; }
        }

        // ---- one file, known by what it is rather than by its name ----
        //
        // A name in in\ may be replaced at any moment by whoever may add files there. A file's identity
        // - its volume and its number on that volume - says whether what a name leads to now is still
        // the very file that was made. (NTFS numbers carry a sequence count, so a deleted file's number
        // does not come back for the next file made.)
        internal struct FileId
        {
            public bool Known;
            public uint Volume;
            public ulong Index;
        }

        // The identity of the file an open handle stands for; false (and an unknown id) on failure.
        public static bool IdOf(SafeFileHandle h, out FileId id)
        {
            id = new FileId();
            try
            {
                ByHandleInfo info;
                if (h == null || h.IsInvalid || !GetFileInformationByHandle(h, out info)) return false;
                id.Volume = info.VolumeSerial;
                id.Index = ((ulong)info.IndexHigh << 32) | info.IndexLow;
                id.Known = true;
                return true;
            }
            catch { return false; }
        }

        // Whether a file found under the name may be given a new time: the very file `mine` names, a
        // plain file - not a folder, not a link - and under no other name. (A second name would be a
        // hard link that somebody else could have chosen; the file this process makes has one name.)
        internal static bool SameFile(FileId mine, uint attributes, uint links, uint volume, ulong index)
        {
            if (!mine.Known) return false;
            if ((attributes & (AttrReparsePoint | AttrDirectory)) != 0) return false;
            if (links != 1) return false;
            return volume == mine.Volume && index == mine.Index;
        }

        // Gives the file at `path` a new last-write time, and nothing else - only when it is the file
        // `mine` names (see SameFile). Opened without following a link (a link would be opened as
        // itself, and refused), never as a folder (no backup semantics), for its attributes alone: its
        // content is never opened, read or written. True when the time was changed; false when the
        // name leads to anything else, or to nothing.
        //
        // The new time is now, and never the time it already had: the SYSTEM helper only looks for a
        // change (see HeartbeatWatch).
        public static bool TouchIfSame(string path, FileId mine)
        {
            if (!mine.Known) return false;
            try
            {
                using (SafeFileHandle h = CreateFile(path, FileReadAttributes | FileWriteAttributes, ShareAll, IntPtr.Zero,
                    OpenExisting, FlagOpenReparsePoint, IntPtr.Zero))
                {
                    if (h.IsInvalid) return false;
                    ByHandleInfo info;
                    if (!GetFileInformationByHandle(h, out info)) return false;
                    ulong index = ((ulong)info.IndexHigh << 32) | info.IndexLow;
                    if (!SameFile(mine, info.Attributes, info.Links, info.VolumeSerial, index)) return false;

                    long now = DateTime.UtcNow.ToFileTimeUtc();
                    if (now == info.LastWriteTime) now++;
                    // FILE_BASIC_INFO: creation, last access, last write and change time (8 bytes each),
                    // then the attributes; 40 bytes with its padding. Zero leaves a field as it is.
                    IntPtr p = Marshal.AllocHGlobal(BasicInfoSize);
                    try
                    {
                        for (int i = 0; i < BasicInfoSize; i += 4) Marshal.WriteInt32(p, i, 0);
                        Marshal.WriteInt64(p, 16, now);
                        return SetFileInformationByHandle(h, FileBasicInfo, p, BasicInfoSize);
                    }
                    finally { Marshal.FreeHGlobal(p); }
                }
            }
            catch { return false; }
        }

        private const uint FileWriteAttributes = 0x0100;
        private const int FileBasicInfo = 0, BasicInfoSize = 40;

        // ---- a file handed to the elevated setup ----

        // Opens a file an unprivileged caller named, for the elevated setup to hash and copy from this
        // one handle (so nothing can be swapped between the check and the copy): a plain file - not a
        // folder, not a link (opened as itself, then refused) - of at most maxBytes, on a local disk
        // volume (its path as Windows resolved it, so a link somewhere along the way to a share or a
        // device is refused too - though the opening itself has followed it by then). Shared with
        // readers only, so it cannot change while it is read. Null, and why, otherwise.
        public static FileStream OpenLocalPlainFile(string path, long maxBytes, out string why)
        {
            why = null;
            SafeFileHandle h = null;
            try
            {
                h = CreateFile(path, GenericRead, ShareRead, IntPtr.Zero, OpenExisting, FlagOpenReparsePoint, IntPtr.Zero);
                if (h.IsInvalid) { why = "cannot open it (error " + Marshal.GetLastWin32Error() + ")"; return null; }
                ByHandleInfo info;
                if (!GetFileInformationByHandle(h, out info)) { why = "unreadable (error " + Marshal.GetLastWin32Error() + ")"; return null; }
                if ((info.Attributes & AttrReparsePoint) != 0) { why = "a reparse point"; return null; }
                if ((info.Attributes & AttrDirectory) != 0) { why = "a folder"; return null; }
                long size = ((long)info.SizeHigh << 32) | info.SizeLow;
                if (size > maxBytes) { why = size + " bytes"; return null; }
                StringBuilder final = new StringBuilder(1024);
                int n = GetFinalPathNameByHandle(h, final, final.Capacity, VolumeNameNt);
                if (n <= 0 || n >= final.Capacity) { why = "its path cannot be read (error " + Marshal.GetLastWin32Error() + ")"; return null; }
                if (!LocalDiskPath(final.ToString())) { why = "not on a local disk (" + final + ")"; return null; }
                FileStream fs = new FileStream(h, FileAccess.Read);
                h = null;   // the stream owns it now
                return fs;
            }
            catch (Exception ex) { why = ex.Message; return null; }
            finally { if (h != null) h.Dispose(); }
        }

        // A path as Windows resolved it (VOLUME_NAME_NT) on a disk volume of this computer:
        // \Device\HarddiskVolume<n>\... - not a share (\Device\Mup), a RAM disk or other device, nor a
        // volume shadow copy.
        internal static bool LocalDiskPath(string nt)
        {
            const string Prefix = @"\Device\HarddiskVolume";
            if (string.IsNullOrEmpty(nt) || !nt.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;
            int i = Prefix.Length;
            if (i >= nt.Length || !char.IsDigit(nt[i])) return false;
            while (i < nt.Length && char.IsDigit(nt[i])) i++;
            return i == nt.Length || nt[i] == '\\';
        }

        // Whether a folder, followed wherever its path leads, is on a disk volume of this computer
        // (see LocalDiskPath): where the overlay may put what the elevated setup is to take, so that it
        // will take it.
        public static bool FolderOnLocalDisk(string dir)
        {
            try
            {
                using (SafeFileHandle h = CreateFile(dir, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting,
                    FlagBackupSemantics, IntPtr.Zero))
                {
                    if (h.IsInvalid) return false;
                    StringBuilder final = new StringBuilder(1024);
                    int n = GetFinalPathNameByHandle(h, final, final.Capacity, VolumeNameNt);
                    return n > 0 && n < final.Capacity && LocalDiskPath(final.ToString());
                }
            }
            catch { return false; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, int size, int flags);

        private const uint GenericRead = 0x80000000, ShareRead = 1;
        private const int VolumeNameNt = 0x2;

        // Renames whatever goes by this name - a folder, or a link as itself - to newName in the same
        // folder, by a handle opened without following it. The parent must be admin-only, so that what
        // the name stands for cannot be swapped by anybody else. True when nothing is left at the old
        // name (also when there was nothing to begin with).
        public static bool RenameAside(string path, string newName, StringBuilder notes)
        {
            try
            {
                using (SafeFileHandle h = CreateFile(path, Delete | FileReadAttributes | Synchronize, ShareAll, IntPtr.Zero,
                    OpenExisting, FlagOpenReparsePoint | FlagBackupSemantics, IntPtr.Zero))
                {
                    if (h.IsInvalid)
                    {
                        int e = Marshal.GetLastWin32Error();
                        if (e == 2 || e == 3) return true;   // not there
                        Say(notes, "could not open " + path + " to move it aside (error " + e + ")");
                        return false;
                    }
                    // FILE_RENAME_INFO: a BOOLEAN ReplaceIfExists (a DWORD-sized union in newer headers),
                    // a HANDLE RootDirectory, a DWORD FileNameLength in bytes, then the name.
                    //
                    // The new name goes in as a full path in the same folder. A bare name is NOT renamed
                    // in place: SetFileInformationByHandle resolves it against the process's current
                    // directory and MOVES the folder there (System32, for the elevated setup) - seen on
                    // Windows 11 26200 when testing this on 28 Dec 2026. The parent is admin-only, so its
                    // path leads where it did when it was checked.
                    if (newName.IndexOfAny(new char[] { '\\', '/', ':' }) >= 0)
                    { Say(notes, "not a plain name: " + newName); return false; }
                    string target = Path.Combine(Path.GetDirectoryName(path), newName);
                    int nameOffset = 2 * IntPtr.Size + 4;
                    int nameBytes = target.Length * 2;
                    int size = (nameOffset + nameBytes + 2 + 7) & ~7;
                    IntPtr buf = Marshal.AllocHGlobal(size);
                    try
                    {
                        for (int i = 0; i < size; i++) Marshal.WriteByte(buf, i, 0);   // no replacing, no root
                        Marshal.WriteInt32(buf, 2 * IntPtr.Size, nameBytes);
                        Marshal.Copy(target.ToCharArray(), 0, IntPtr.Add(buf, nameOffset), target.Length);
                        if (SetFileInformationByHandle(h, FileRenameInfo, buf, size)) return true;
                        Say(notes, "could not move " + path + " aside (error " + Marshal.GetLastWin32Error() + ")");
                        return false;
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            catch (Exception ex)
            {
                Say(notes, "moving " + path + " aside failed: " + ex.Message);
                return false;
            }
        }

        // Deletes what goes by this name, and if it is a real folder everything in it, by handles alone:
        // each entry is opened relative to the handle of the folder it was listed in, never by a path
        // that could be re-resolved, and without following a link - a junction or symbolic link is
        // deleted as itself, never entered. The parent of `path` must be admin-only. Whatever cannot be
        // deleted is left and reported. True when it is all gone.
        public static bool DeleteTree(string path, StringBuilder notes)
        {
            try
            {
                using (SafeFileHandle h = CreateFile(path, Delete | FileReadAttributes | FileListDirectory | Synchronize,
                    ShareAll, IntPtr.Zero, OpenExisting, FlagOpenReparsePoint | FlagBackupSemantics, IntPtr.Zero))
                {
                    if (h.IsInvalid)
                    {
                        int e = Marshal.GetLastWin32Error();
                        if (e == 2 || e == 3) return true;   // not there
                        Say(notes, "could not open " + path + " to delete it (error " + e + ")");
                        return false;
                    }
                    int budget = MaxEntries;
                    return DeleteByHandle(h, path, 0, ref budget, notes);
                }
            }
            catch (Exception ex)
            {
                Say(notes, "deleting " + path + " failed: " + ex.Message);
                return false;
            }
        }

        private static bool DeleteByHandle(SafeFileHandle h, string shown, int depth, ref int budget, StringBuilder notes)
        {
            ByHandleInfo info;
            if (!GetFileInformationByHandle(h, out info))
            {
                Say(notes, shown + ": unreadable (error " + Marshal.GetLastWin32Error() + "), left");
                return false;
            }
            bool folder = (info.Attributes & AttrDirectory) != 0, link = (info.Attributes & AttrReparsePoint) != 0;
            if (folder && !link)
            {
                if (depth >= MaxDepth) { Say(notes, shown + ": nested too deep, left"); return false; }
                bool all = true;
                foreach (KeyValuePair<string, uint> entry in ListNames(h, shown, ref budget, notes))
                {
                    string name = entry.Key;
                    // Only a real folder is opened to be listed: on a file the same right is "read its
                    // content", which its maker may deny administrators - delete needs no such thing.
                    bool listIt = (entry.Value & AttrDirectory) != 0 && (entry.Value & AttrReparsePoint) == 0;
                    int status;
                    using (SafeFileHandle child = OpenChild(h, name, listIt, out status))
                    {
                        if (child == null)
                        {
                            Say(notes, shown + "\\" + name + ": could not be opened (0x" + status.ToString("X8") + "), left");
                            all = false;
                            continue;
                        }
                        if (!DeleteByHandle(child, shown + "\\" + name, depth + 1, ref budget, notes)) all = false;
                    }
                }
                if (!all) return false;   // a folder cannot go while something is left in it
            }
            int err;
            if (MarkDeleted(h, out err)) return true;
            Say(notes, shown + ": not deleted (error " + err + ")");
            return false;
        }

        // The names in a folder and their attributes, by its handle (FILE_FULL_DIR_INFO entries), at
        // most `budget` of them.
        private static List<KeyValuePair<string, uint>> ListNames(SafeFileHandle dir, string shown, ref int budget, StringBuilder notes)
        {
            List<KeyValuePair<string, uint>> names = new List<KeyValuePair<string, uint>>();
            const int size = 64 * 1024;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                while (true)
                {
                    if (!GetFileInformationByHandleEx(dir, FileFullDirectoryInfo, buf, size))
                    {
                        int e = Marshal.GetLastWin32Error();
                        if (e != 18) Say(notes, shown + ": listing stopped (error " + e + ")");   // 18 = no more files
                        break;
                    }
                    int offset = 0;
                    while (true)
                    {
                        IntPtr entry = IntPtr.Add(buf, offset);
                        int next = Marshal.ReadInt32(entry, 0);
                        uint attributes = (uint)Marshal.ReadInt32(entry, 56);
                        int nameBytes = Marshal.ReadInt32(entry, 60);
                        string name = Marshal.PtrToStringUni(IntPtr.Add(entry, 68), nameBytes / 2);
                        if (name != "." && name != "..")
                        {
                            if (--budget < 0) { Say(notes, shown + ": too many entries, the rest left"); return names; }
                            names.Add(new KeyValuePair<string, uint>(name, attributes));
                        }
                        if (next <= 0) break;
                        offset += next;
                        if (offset >= size) break;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return names;
        }

        // An entry of a folder, opened relative to the folder's handle, as itself (a link is not
        // followed), for deleting it and - if it is a folder - listing it. Null with the NTSTATUS on
        // failure.
        private static SafeFileHandle OpenChild(SafeFileHandle parent, string name, bool list, out int status)
        {
            status = 0;
            IntPtr text = Marshal.StringToHGlobalUni(name);
            IntPtr us = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(UnicodeString)));
            bool added = false;
            try
            {
                UnicodeString u;
                u.Length = (ushort)(name.Length * 2);
                u.MaximumLength = (ushort)(name.Length * 2 + 2);
                u.Buffer = text;
                Marshal.StructureToPtr(u, us, false);

                parent.DangerousAddRef(ref added);
                ObjectAttributes oa = new ObjectAttributes();
                oa.Length = Marshal.SizeOf(typeof(ObjectAttributes));
                oa.RootDirectory = parent.DangerousGetHandle();
                oa.ObjectName = us;
                oa.Attributes = ObjCaseInsensitive;

                SafeFileHandle h;
                IoStatusBlock io;
                status = NtCreateFile(out h, Delete | FileReadAttributes | Synchronize | (list ? FileListDirectory : 0), ref oa, out io,
                    IntPtr.Zero, 0, ShareAll, FileOpen, OptOpenReparsePoint | OptSynchronousIoNonAlert | OptOpenForBackupIntent,
                    IntPtr.Zero, 0);
                if (status < 0 || h == null || h.IsInvalid)
                {
                    if (h != null) h.Dispose();
                    return null;
                }
                return h;
            }
            finally
            {
                if (added) parent.DangerousRelease();
                Marshal.FreeHGlobal(us);
                Marshal.FreeHGlobal(text);
            }
        }

        // Marks what the handle stands for (a file, an empty folder, or a link as itself) for deletion.
        // POSIX-style where Windows has it (10 1809 and later): the name goes at once even while
        // somebody else holds it open, and read-only does not stop it.
        private static bool MarkDeleted(SafeFileHandle h, out int err)
        {
            err = 0;
            IntPtr p = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(p, DispositionDelete | DispositionPosix | DispositionIgnoreReadOnly);
                if (SetFileInformationByHandle(h, FileDispositionInfoEx, p, 4)) return true;
                Marshal.WriteInt32(p, 1);   // FILE_DISPOSITION_INFO: one BOOLEAN, DeleteFile = TRUE
                if (SetFileInformationByHandle(h, FileDispositionInfo, p, 1)) return true;
                err = Marshal.GetLastWin32Error();
                return false;
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        // The files directly in an admin-only folder (stage\, out\), nothing below it. Nobody else can
        // add, rename or remove entries in such a folder, so deleting by path is deleting what was
        // listed; a file that is a hard link or a symbolic link loses only that name.
        public static int DeleteFiles(string dir, StringBuilder notes)
        {
            int n = 0;
            try
            {
                if (!Directory.Exists(dir) || IsReparsePointQuiet(dir, notes)) return 0;
                if (!IsAdminOnly(dir, notes)) { Say(notes, dir + " is not admin-only: its files are left alone"); return 0; }
                foreach (string f in Directory.GetFiles(dir))
                {
                    try { File.Delete(f); n++; }
                    catch (Exception ex) { Say(notes, f + ": " + ex.Message); }
                }
            }
            catch (Exception ex) { Say(notes, "files in " + dir + ": " + ex.Message); }
            return n;
        }

        private static void Say(StringBuilder notes, string msg)
        {
            if (notes != null) notes.Append(msg).Append("\n");
            else TempIpc.HelperLog(msg);
        }
    }
}
