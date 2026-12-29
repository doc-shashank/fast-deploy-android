using System.Reflection;
using FastDeploy.Application;
using FastDeploy.Cli;
using FastDeploy.Domain;
using FastDeploy.Domain.Devices;
using FastDeploy.Infrastructure;
using NetArchTest.Rules;
using Xunit;

namespace FastDeploy.ArchitectureTests;

public sealed class CleanCliArchitectureTests
{
    private static readonly Assembly DomainAssembly = typeof(Result).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(FastDeploy.Application.DependencyInjection).Assembly;
    private static readonly Assembly InfrastructureAssembly = typeof(FastDeploy.Infrastructure.DependencyInjection).Assembly;
    private static readonly Assembly CliAssembly = typeof(Program).Assembly;

    [Fact]
    public void Domain_DependsOnNoOtherLayerOrFramework()
    {
        var result = Types.InAssembly(DomainAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "FastDeploy.Application",
                "FastDeploy.Infrastructure",
                "FastDeploy.Cli",
                "System.CommandLine",
                "System.Console",
                "System.Text.Json",
                "Microsoft.Extensions")
            .GetResult();

        Assert.True(result.IsSuccessful,
            "Offending Domain types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void Application_DoesNotDependOnInfrastructureOrCliOrConsole()
    {
        var result = Types.InAssembly(ApplicationAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "FastDeploy.Infrastructure",
                "FastDeploy.Cli",
                "System.CommandLine",
                "System.Console",
                "Spectre.Console")
            .GetResult();

        Assert.True(result.IsSuccessful,
            "Offending Application types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void Infrastructure_DoesNotDependOnCliOrCommandLine()
    {
        var result = Types.InAssembly(InfrastructureAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "FastDeploy.Cli",
                "System.CommandLine",
                "Spectre.Console")
            .GetResult();

        Assert.True(result.IsSuccessful,
            "Offending Infrastructure types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void CliCommands_DoNotDependOnInfrastructureDirectly()
    {
        var result = Types.InAssembly(CliAssembly)
            .That()
            .ResideInNamespaceStartingWith("FastDeploy.Cli.Commands")
            .ShouldNot()
            .HaveDependencyOn("FastDeploy.Infrastructure")
            .GetResult();

        Assert.True(result.IsSuccessful,
            "Offending CLI Command types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void DomainEntities_HaveNoPublicSetters()
    {
        var entityTypes = new[] { typeof(Device), typeof(FastDeploy.Domain.Deployments.ApkArtifact) };
        foreach (var type in entityTypes)
        {
            var publicSetters = type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.SetMethod is not null && p.SetMethod.IsPublic)
                .Select(p => $"{type.Name}.{p.Name}")
                .ToList();

            Assert.Empty(publicSetters);
        }
    }
}
