using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Testably.Abstractions.Testing;
using WheelWizard.AutoUpdating;
using WheelWizard.AutoUpdating.Platforms;
using WheelWizard.GitHub.Domain;
using WheelWizard.ProgramInstallation;
using WheelWizard.Shared;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.Processes;

namespace WheelWizard.Test.Features.AutoUpdating;

public class UpdatePlatformTests
{
    public enum Target
    {
        Linux,
        Portable,
        Installed,
    }

    [Fact]
    public async Task Linux_StartsScriptBeforeExiting()
    {
        var fixture = new Fixture(Target.Linux);

        Assert.True((await fixture.UpdateAsync()).IsSuccess);

        Received.InOrder(() =>
        {
            fixture.Processes.Start(Arg.Is<ProcessStartInfo>(info => info.FileName == "/usr/bin/env"));
            fixture.Application.Exit(0);
        });
        var script = fixture.Fs.File.ReadAllText(fixture.Fs.Path.Combine(fixture.Directory, "update.sh"));
        Assert.Contains("mv ", script);
        Assert.Contains("BozoWizard_new", script);
        Assert.Equal("old", fixture.Fs.File.ReadAllText(fixture.Application.ExecutablePath!));
    }

    [Fact]
    public async Task Portable_UnpacksTheProgramAndSwapsItAfterExit()
    {
        var fixture = new Fixture(Target.Portable);

        Assert.True((await fixture.UpdateAsync()).IsSuccess);

        Assert.Equal("new", fixture.Fs.File.ReadAllText(fixture.Fs.Path.Combine(fixture.Directory, "BozoWizard_new.exe")));
        Assert.Equal("old", fixture.Fs.File.ReadAllText(fixture.Application.ExecutablePath!));
        Received.InOrder(() =>
        {
            fixture.Processes.Start(Arg.Is<ProcessStartInfo>(info => info.Verb == "" && Script(info).Contains("BozoWizard_new.exe")));
            fixture.Application.Exit(0);
        });
    }

    [Fact]
    public async Task Installed_RunsTheInstallerAsAdministrator()
    {
        var fixture = new Fixture(Target.Installed);

        Assert.True((await fixture.UpdateAsync()).IsSuccess);

        Received.InOrder(() =>
        {
            fixture.Processes.Start(
                Arg.Is<ProcessStartInfo>(info =>
                    info.Verb == "runas" && info.FileName.EndsWith("BozoWizard-Setup.exe") && info.Arguments.Contains("/SILENT")
                )
            );
            fixture.Application.Exit(0);
        });
    }

    [Fact]
    public async Task DeclinedAdministratorQuestion_KeepsRunning()
    {
        var fixture = new Fixture(Target.Installed);
        fixture.Processes.When(value => value.Start(Arg.Any<ProcessStartInfo>())).Do(_ => throw new Win32Exception(1223));

        Assert.True((await fixture.UpdateAsync()).IsFailure);

        fixture.Application.DidNotReceive().Exit(Arg.Any<int>());
    }

    [Theory]
    [InlineData(Target.Linux, null)]
    [InlineData(Target.Portable, null)]
    [InlineData(Target.Installed, null)]
    [InlineData(Target.Linux, "sha256:00")]
    [InlineData(Target.Portable, "sha256:00")]
    [InlineData(Target.Installed, "sha256:00")]
    public async Task DownloadThatIsNotWhatWasPublished_IsNeverRun(Target target, string? digest)
    {
        var fixture = new Fixture(target);
        fixture.Asset.Digest = digest;

        Assert.True((await fixture.UpdateAsync()).IsFailure);

        Assert.Empty(fixture.Processes.ReceivedCalls());
        fixture.Application.DidNotReceive().Exit(Arg.Any<int>());
    }

    [Theory]
    [InlineData(Target.Linux)]
    [InlineData(Target.Portable)]
    [InlineData(Target.Installed)]
    public async Task FailedDownload_DoesNotStartAnythingOrExit(Target target)
    {
        var fixture = new Fixture(target);
        fixture.IsOffline = true;

        var result = await fixture.UpdateAsync();

        Assert.True(result.IsFailure);
        Assert.Equal("offline", result.Error.Message);
        Assert.Empty(fixture.Processes.ReceivedCalls());
        fixture.Application.DidNotReceive().Exit(Arg.Any<int>());
    }

    [Theory]
    [InlineData(Target.Linux)]
    [InlineData(Target.Portable)]
    [InlineData(Target.Installed)]
    public async Task CancelledDownload_DoesNotStartAnythingOrExit(Target target)
    {
        var fixture = new Fixture(target);
        using var cancellation = new CancellationTokenSource();
        fixture.OnDownload = cancellation.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.UpdateAsync(cancellation.Token));

        Assert.Empty(fixture.Processes.ReceivedCalls());
        fixture.Application.DidNotReceive().Exit(Arg.Any<int>());
    }

    [Theory]
    [InlineData(Target.Linux)]
    [InlineData(Target.Portable)]
    [InlineData(Target.Installed)]
    public async Task FailedStart_DoesNotExit(Target target)
    {
        var fixture = new Fixture(target);
        fixture.Processes.When(value => value.Start(Arg.Any<ProcessStartInfo>())).Do(_ => throw new IOException("blocked"));

        Assert.True((await fixture.UpdateAsync()).IsFailure);

        fixture.Application.DidNotReceive().Exit(Arg.Any<int>());
    }

    [Theory]
    [InlineData(Target.Linux, Architecture.X64, "BozoWizard_Linux")]
    [InlineData(Target.Linux, Architecture.Arm64, "BozoWizard_arm64_Linux")]
    [InlineData(Target.Portable, Architecture.X64, "BozoWizard-Portable.zip")]
    [InlineData(Target.Installed, Architecture.X64, "BozoWizard-Setup.exe")]
    public void AssetSelection_FollowsHowTheProgramGotHere(Target target, Architecture architecture, string name)
    {
        var fixture = new Fixture(target);
        fixture.Application.Architecture.Returns(architecture);
        string[] names = ["BozoWizard_Linux", "BozoWizard_arm64_Linux", "BozoWizard-Portable.zip", "BozoWizard-Setup.exe"];
        var release = new GithubRelease
        {
            TagName = "v1.0.0",
            Assets = names.Select(asset => new GithubAsset { Name = asset, BrowserDownloadUrl = $"https://example.test/{asset}" }).ToList(),
        };
        Assert.Equal(name, fixture.Platform.GetAssetForCurrentPlatform(release)!.Name);
    }

    private static string Script(ProcessStartInfo info) => Encoding.Unicode.GetString(Convert.FromBase64String(info.ArgumentList[^1]));

    private sealed class Fixture
    {
        public MockFileSystem Fs { get; }
        public IDownloadService Downloads { get; } = Substitute.For<IDownloadService>();
        public IApplicationProcess Application { get; } = Substitute.For<IApplicationProcess>();
        public IProcessLauncher Processes { get; } = Substitute.For<IProcessLauncher>();
        public IUpdatePlatform Platform { get; }
        public GithubAsset Asset { get; }
        public string Directory { get; }
        public Action? OnDownload { get; set; }
        public bool IsOffline { get; set; }

        public Fixture(Target target)
        {
            var windows = target != Target.Linux;
            Fs = new MockFileSystem(options => options.SimulatingOperatingSystem(windows ? SimulationMode.Windows : SimulationMode.Linux));
            Directory = windows ? "C:\\Application Files" : "/application files";
            Fs.Directory.CreateDirectory(Directory);
            var executable = Fs.Path.Combine(Directory, windows ? "BozoWizard.exe" : "BozoWizard");
            Fs.File.WriteAllText(executable, "old");
            Application.ExecutablePath.Returns(executable);
            Application.WorkingDirectory.Returns(Directory);
            var installation = Substitute.For<IProgramInstallation>();
            installation.Kind.Returns(target == Target.Installed ? ProgramKind.Installed : ProgramKind.Portable);
            Platform = windows
                ? new WindowsUpdatePlatform(Fs, Downloads, Application, Processes, installation)
                : new LinuxUpdatePlatform(Fs, Downloads, Application, Processes);

            var content = target == Target.Portable ? Zip() : "new"u8.ToArray();
            Asset = new()
            {
                Name = target switch
                {
                    Target.Portable => "BozoWizard-Portable.zip",
                    Target.Installed => "BozoWizard-Setup.exe",
                    _ => "BozoWizard_Linux",
                },
                BrowserDownloadUrl = "https://example.test/update",
                Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),
            };
            Downloads
                .DownloadAsync(default!, default!, default, default, default)
                .ReturnsForAnyArgs(call =>
                {
                    OnDownload?.Invoke();
                    if (IsOffline)
                        return Fail("offline");
                    var file = call.ArgAt<string>(1);
                    Fs.Directory.CreateDirectory(Fs.Path.GetDirectoryName(file)!);
                    Fs.File.WriteAllBytes(file, content);
                    return Ok(file);
                });
        }

        public Task<OperationResult> UpdateAsync(CancellationToken cancellation = default) =>
            Platform.ExecuteUpdateAsync(Asset, cancellationToken: cancellation);

        private static byte[] Zip()
        {
            var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            using (var writer = new StreamWriter(archive.CreateEntry("BozoWizard.exe").Open()))
                writer.Write("new");
            return stream.ToArray();
        }
    }
}
