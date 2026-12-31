using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace VoltManager.Features.Updates;

/// <summary>Reads the exact checked file as data, without loading its assembly or starting a process.</summary>
internal static class TargetBoundSetupCapability
{
    internal static bool IsSupported(Stream installer)
    {
        long original = installer.Position;
        try
        {
            installer.Position = 0;
            using var pe = new PEReader(installer, PEStreamOptions.LeaveOpen);
            if (!pe.HasMetadata) return false;
            MetadataReader metadata = pe.GetMetadataReader();
            if (!metadata.IsAssembly) return false;
            bool supported = false;
            foreach (CustomAttributeHandle handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
            {
                CustomAttribute attribute = metadata.GetCustomAttribute(handle);
                if (!IsAssemblyMetadataAttribute(metadata, attribute.Constructor)) continue;
                BlobReader args = metadata.GetBlobReader(attribute.Value);
                if (args.ReadUInt16() != 1) return false;
                string? key = args.ReadSerializedString();
                if (!string.Equals(key, UpdateSessionProtocol.TargetBindingMetadataKey, StringComparison.Ordinal)) continue;
                if (supported || !string.Equals(args.ReadSerializedString(), UpdateSessionProtocol.TargetBindingMetadataValue, StringComparison.Ordinal) ||
                    args.ReadUInt16() != 0 || args.RemainingBytes != 0) return false;
                supported = true;
            }
            return supported;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
        finally { installer.Position = original; }
    }

    private static bool IsAssemblyMetadataAttribute(MetadataReader metadata, EntityHandle constructor)
    {
        if (constructor.Kind != HandleKind.MemberReference) return false;
        MemberReference member = metadata.GetMemberReference((MemberReferenceHandle)constructor);
        if (!metadata.StringComparer.Equals(member.Name, ".ctor") || member.Parent.Kind != HandleKind.TypeReference) return false;
        if (!metadata.GetBlobBytes(member.Signature).AsSpan().SequenceEqual(new byte[] { 0x20, 0x02, 0x01, 0x0e, 0x0e })) return false;
        TypeReference type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
        if (!metadata.StringComparer.Equals(type.Name, "AssemblyMetadataAttribute") ||
            !metadata.StringComparer.Equals(type.Namespace, "System.Reflection") ||
            type.ResolutionScope.Kind != HandleKind.AssemblyReference) return false;
        AssemblyReference assembly = metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope);
        return metadata.StringComparer.Equals(assembly.Name, "mscorlib") || metadata.StringComparer.Equals(assembly.Name, "System.Runtime");
    }
}
