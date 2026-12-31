using System.IO;
using VoltManager.Features.Updates;

// A harmless managed test assembly serves as a valid PE fixture. It is not executed during inspection.
[assembly: System.Reflection.AssemblyMetadata(UpdateSessionProtocol.TargetBindingMetadataKey, UpdateSessionProtocol.TargetBindingMetadataValue)]

namespace VoltManager.Tests;

public sealed class TargetBoundSetupCapabilityTests
{
    [Fact]
    public void Reads_the_verified_stream_and_does_not_close_or_change_its_position()
    {
        byte[] image = File.ReadAllBytes(typeof(TargetBoundSetupCapabilityTests).Assembly.Location);
        using var fixture = new MemoryStream(image, writable: false);
        fixture.Position = 17;
        Assert.True(TargetBoundSetupCapability.IsSupported(fixture));
        Assert.Equal(17, fixture.Position);
        using var held = UpdateTestHelpers.CreateVerifiedDownload(payload: image);
        held.VerifyOrThrow();
        Assert.True(held.ReadTargetBindingCapability());
        held.VerifyOrThrow();
    }

    [Fact]
    public void Missing_or_malformed_capability_is_not_accepted()
    {
        using var older = File.OpenRead(typeof(UpdateService).Assembly.Location);
        Assert.False(TargetBoundSetupCapability.IsSupported(older));
        using var malformed = new MemoryStream([0x4D, 0x5A, 0x00, 0x00]);
        Assert.False(TargetBoundSetupCapability.IsSupported(malformed));
        Assert.Equal(0, malformed.Position);
    }

    [Fact]
    public void Classifier_never_uses_another_install_as_the_running_target()
    {
        const string image = @"C:\Program Files\VoltManager\VoltManager.exe";
        Assert.Equal(UpdateInstallKind.Installed, UpdatePackagePolicy.Classify(image, () => @"c:\Program Files\VoltManager\", _ => true));
        Assert.Equal(UpdateInstallKind.Portable, UpdatePackagePolicy.Classify(image, () => @"C:\Installed Elsewhere", _ => throw new InvalidOperationException()));
        Assert.Equal(UpdateInstallKind.Portable, UpdatePackagePolicy.Classify(image, () => null, _ => throw new InvalidOperationException()));
        Assert.Equal(UpdateInstallKind.Unknown, UpdatePackagePolicy.Classify(image, () => @"C:\Installed Elsewhere", _ => true, _ => true));
        Assert.Equal(UpdateInstallKind.Unknown, UpdatePackagePolicy.Classify(image, () => throw new IOException(), _ => true));
        Assert.Equal(UpdateInstallKind.Unknown, UpdatePackagePolicy.Classify(image, () => @"C:\Program Files\VoltManager", _ => false));
    }
}
