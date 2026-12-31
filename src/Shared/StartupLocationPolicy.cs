using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace VoltManager.Startup;

internal enum StartupLocation { Unknown, Unsuitable, Protected }

/// <summary>Read-only checks on the actual image and directories, not a verdict based on a folder name.</summary>
internal static class StartupLocationPolicy
{
    internal enum Entry { Ancestor, Directory, Image }
    private const string Administrators = "S-1-5-32-544", SystemAccount = "S-1-5-18";
    private const string Installer = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    internal static StartupLocation Inspect(string image) => Inspect(image, ReadEntry, IsFixedSystemPath);

    private static bool IsFixedSystemPath(string root)
    {
        // Accept local volumes anchored by the machine's Program Files known folders;
        // never infer protection merely from a matching directory prefix.
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string pf = Environment.GetFolderPath(folder);
            if (pf.Length > 0 && string.Equals(Path.GetPathRoot(pf), root, StringComparison.OrdinalIgnoreCase))
                return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        return false;
    }

    internal static bool IsImagePath(string? image)
    {
        if (image == null || image.Length < 4 || !(image[0] >= 'a' && image[0] <= 'z' || image[0] >= 'A' && image[0] <= 'Z') ||
            image[1] != ':' || image[2] != '\\') return false;
        string[] names = image.Substring(3).Split('\\');
        if (names.Length < 2 || !string.Equals(names[names.Length - 1], "VoltManager.exe", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (string part in names)
        {
            if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)) return false;
            foreach (char c in part) if (c < 32 || "<>:\"/|?*%".IndexOf(c) >= 0) return false;
        }
        return true;
    }

    internal static StartupLocation Inspect(string image, Func<string, Entry, StartupLocation> read, Func<string, bool> fixedVolume)
    {
        if (!IsImagePath(image)) return StartupLocation.Unsuitable;
        try
        {
            string root = image.Substring(0, 3);
            if (!fixedVolume(root)) return StartupLocation.Unknown;
            string[] parts = image.Substring(3).Split('\\');
            string path = root;
            for (int i = 0; i <= parts.Length; i++)
            {
                Entry kind = i == parts.Length ? Entry.Image : i == parts.Length - 1 ? Entry.Directory : Entry.Ancestor;
                StartupLocation location = read(path, kind);
                if (location != StartupLocation.Protected) return location;
                if (i < parts.Length) path += (i == 0 ? "" : "\\") + parts[i];
            }
            return StartupLocation.Protected;
        }
        catch (FileNotFoundException) { return StartupLocation.Unsuitable; }
        catch (DirectoryNotFoundException) { return StartupLocation.Unsuitable; }
        catch (Exception) { return StartupLocation.Unknown; }
    }

    private static StartupLocation ReadEntry(string path, Entry kind)
    {
        FileAttributes flags = File.GetAttributes(path);
        if ((flags & FileAttributes.ReparsePoint) != 0 || ((flags & FileAttributes.Directory) == 0) != (kind == Entry.Image))
            return StartupLocation.Unsuitable;
        const AccessControlSections sections = AccessControlSections.Owner | AccessControlSections.Access;
        FileSystemSecurity acl = kind == Entry.Image ? new FileInfo(path).GetAccessControl(sections) : new DirectoryInfo(path).GetAccessControl(sections);
        var sd = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
        return Evaluate(sd, kind);
    }

    internal static StartupLocation Evaluate(RawSecurityDescriptor sd, Entry kind)
    {
        if (sd.Owner == null) return StartupLocation.Unknown;
        if (sd.DiscretionaryAcl == null || (sd.ControlFlags & ControlFlags.DiscretionaryAclPresent) == 0)
            return StartupLocation.Unsuitable;
        int allowedChanges = 0, deniedChanges = 0;
        bool ownerRights = false;
        foreach (GenericAce ace in sd.DiscretionaryAcl)
        {
            if ((ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (ace is not CommonAce common || common.IsCallback) return StartupLocation.Unknown;
            string sid = common.SecurityIdentifier.Value;
            ownerRights |= sid == "S-1-3-4";
            if (common.AceQualifier == AceQualifier.AccessDenied) deniedChanges |= ChangeMask(common.AccessMask, kind);
            else if (common.AceQualifier != AceQualifier.AccessAllowed) return StartupLocation.Unknown;
            else if (!Trusted(sid)) allowedChanges |= ChangeMask(common.AccessMask, kind);
        }
        if (!Trusted(sd.Owner.Value)) return ownerRights ? StartupLocation.Unknown : StartupLocation.Unsuitable;
        return ClassifyGrants(allowedChanges, deniedChanges);
    }

    internal static StartupLocation ClassifyGrants(int allowedChanges, int deniedChanges)
    {
        if (allowedChanges == 0) return StartupLocation.Protected;
        // Group memberships and ACE ordering can affect overlapping deny/allow grants.
        // Do not remove an existing registration on the basis of an ambiguous effective grant.
        return (allowedChanges & deniedChanges) != 0 ? StartupLocation.Unknown : StartupLocation.Unsuitable;
    }

    private static bool Trusted(string sid) => sid == Administrators || sid == SystemAccount || sid == Installer;

    internal static bool GrantChangesEntry(string sid, int mask, Entry kind)
        => !Trusted(sid) && ChangeMask(mask, kind) != 0;

    private static int ChangeMask(int mask, Entry kind)
    {
        const int change = (int)(FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes);
        // Creating unrelated siblings in an ancestor (e.g. C:\) is not changing the install tree.
        const int create = (int)(FileSystemRights.WriteData | FileSystemRights.AppendData);
        int relevant = kind == Entry.Ancestor ? change : change | create;
        if ((mask & 0x10000000) != 0) mask |= relevant; // GENERIC_ALL
        if ((mask & 0x40000000) != 0) mask |= create | (int)(FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes);
        return mask & relevant;
    }
}
