using Ampersand.Mozart.WEB.Models;
using Ampersand.Mozart.WEB.Services;

namespace Ampersand.Mozart.Tests;

public class PublishQueueTests
{
    [Fact]
    public async Task WebDeploy_password_is_removed_before_saving_output_from_both_streams()
    {
        var temp = Directory.CreateTempSubdirectory("mozart-publish-");
        try
        {
            const string secret = "only-a-fake.credential";
            var options = new MozartOptions
            {
                DataDirectory = Path.Combine(temp.FullName, "data"),
                DotnetPath = Path.Combine(temp.FullName, "fake-publish.cmd"),
            };
            File.WriteAllText(options.DotnetPath,
                $"@echo off\r\necho msdeploy Password=\"{secret}\"\r\necho diagnostic {secret} 1>&2\r\nexit /b 0\r\n");
            var project = new CicdProject { Name = "TestSite", ProjectPath = Path.Combine(temp.FullName, "Site.csproj") };
            File.WriteAllText(project.ProjectPath, "<Project />");
            var profiles = Directory.CreateDirectory(PublishProfileService.GetProfileFolder(project.ProjectPath));
            File.WriteAllText(Path.Combine(profiles.FullName, "Test.pubxml"), """
                <Project><PropertyGroup>
                    <WebPublishMethod>MSDeploy</WebPublishMethod>
                    <MSDeployServiceURL>https://example.invalid</MSDeployServiceURL>
                    <DeployIisAppPath>example.invalid</DeployIisAppPath>
                </PropertyGroup></Project>
                """);
            project.PublishSecrets["Test"] = secret;
            await using var panel = await new UnityQueueTests.Panel(options).StartAsync();
            var job = await panel.Ops.PublishAsync(project, "Test");
            var latest = Path.Combine(panel.Logs.DirectoryPath, "last-TestSite.log");
            await UnityReleaseTests.Until(() => File.Exists(latest));

            Assert.Equal(JobStatus.Succeeded, job.Status);
            Assert.Contains(secret, job.Arguments);
            Assert.DoesNotContain(secret, job.DisplayArguments);
            Assert.Contains("msdeploy Password=\"***\"", job.PlainLog());
            Assert.Contains("diagnostic ***", job.PlainLog());
            Assert.DoesNotContain(secret, job.PlainLog());
            Assert.DoesNotContain(secret, panel.Logs.ReadText(job.Id));
            Assert.DoesNotContain(secret, File.ReadAllText(latest));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
