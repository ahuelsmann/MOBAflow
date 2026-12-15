// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using global::Moba.Backend.Service;
using global::Moba.Backend.Service.Validation;
using global::Moba.Common.Multiplex;
using global::Moba.Domain;
using global::Moba.SharedUI.Interface;
using global::Moba.Test.Helpers;
using Moq;

internal sealed class LocomotiveManagementViewModelTests
{
    [Test]
    public void SetContext_ProjectsConflictTargetsAndSelectedLocomotiveDetails()
    {
        var multiplexer = new Mock<IMultiplexerProvider>();
        var detector = new DigitalAddressConflictDetector(multiplexer.Object);
        var locomotive = new Locomotive
        {
            Name = "First",
            DigitalAddress = 5,
            Decoder = new LocomotiveDecoderProfile
            {
                CvSnapshots = [new DecoderCvSnapshot { Name = "Current" }]
            }
        };
        var conflicting = new Locomotive { Name = "Second", DigitalAddress = 5 };
        var project = new Project { Locomotives = [locomotive, conflicting] };
        var viewModel = TestRollingStockPages.CreateManagement(detector, Mock.Of<ISolutionSession>());

        viewModel.SetContext(project, locomotive);

        Assert.Multiple(() =>
        {
            Assert.That(viewModel.AddressFindings, Has.Count.EqualTo(1));
            Assert.That(viewModel.AddressFindings[0].TargetIds, Is.EquivalentTo(new[] { locomotive.Id, conflicting.Id }));
            Assert.That(viewModel.DecoderSnapshots.Single().Name, Is.EqualTo("Current"));
            Assert.That(viewModel.Passport!.LocomotiveId, Is.EqualTo(locomotive.Id));
        });
    }

    [Test]
    public void SetContext_ClearsPreviousState()
    {
        var detector = new Mock<IDigitalAddressConflictDetector>();
        detector.Setup(candidate => candidate.Detect(It.IsAny<Project>()))
            .Returns(new DigitalAddressConflictReport([], []));
        var viewModel = TestRollingStockPages.CreateManagement(detector.Object, Mock.Of<ISolutionSession>());

        viewModel.SetContext(new Project(), new Locomotive());
        viewModel.SetContext(null, null);

        Assert.Multiple(() =>
        {
            Assert.That(viewModel.Passport, Is.Null);
            Assert.That(viewModel.AddressFindings, Is.Empty);
            Assert.That(viewModel.DecoderSnapshots, Is.Empty);
        });
    }

    [Test]
    public void ManagementCommands_PersistDisabledWhistleConfiguration()
    {
        var detector = new Mock<IDigitalAddressConflictDetector>();
        detector.Setup(candidate => candidate.Detect(It.IsAny<Project>()))
            .Returns(new DigitalAddressConflictReport([], []));
        var project = new Project();
        var locomotive = new Locomotive();
        project.Locomotives.Add(locomotive);
        var projectContext = new Mock<ISolutionSession>();
        projectContext.Setup(candidate => candidate.SaveSolutionInternalAsync()).Returns(Task.CompletedTask);
        projectContext.SetupGet(candidate => candidate.History).Returns(new global::Moba.SharedUI.Service.SolutionHistoryService());
        var viewModel = TestRollingStockPages.CreateManagement(detector.Object, projectContext.Object);
        viewModel.SetContext(project, locomotive);

        viewModel.AddWhistleRuleCommand.Execute(null);

        Assert.Multiple(() =>
        {
            Assert.That(project.LocomotiveWhistleRules.Single().LocomotiveId, Is.EqualTo(locomotive.Id));
            Assert.That(project.LocomotiveWhistleRules.Single().Enabled, Is.False);
            Assert.That(viewModel.WhistleRules, Has.Count.EqualTo(1));
        });

        viewModel.DeleteSelectedWhistleRuleCommand.Execute(null);

        Assert.Multiple(() =>
        {
            Assert.That(project.LocomotiveWhistleRules, Is.Empty);
            Assert.That(viewModel.WhistleRules, Is.Empty);
        });
        projectContext.Verify(candidate => candidate.SaveSolutionInternalAsync(), Times.Exactly(2));
    }

    [Test]
    public async Task ExportCommands_WriteEscapedPassportAndDeterministicCvBackup()
    {
        var detector = new Mock<IDigitalAddressConflictDetector>();
        detector.Setup(candidate => candidate.Detect(It.IsAny<Project>()))
            .Returns(new DigitalAddressConflictReport([], []));
        var passportPath = Path.Combine(Path.GetTempPath(), $"passport-{Guid.NewGuid():N}.html");
        var cvPath = Path.Combine(Path.GetTempPath(), $"cv-{Guid.NewGuid():N}.json");
        var picker = new Mock<IFilePickerService>();
        picker.Setup(candidate => candidate.SaveHtmlFileAsync(It.IsAny<string>())).ReturnsAsync(passportPath);
        picker.Setup(candidate => candidate.SaveJsonFileAsync(It.IsAny<string>())).ReturnsAsync(cvPath);
        var locomotive = new Locomotive
        {
            Name = "<Depot>",
            Decoder = new LocomotiveDecoderProfile
            {
                Protocol = DecoderProtocol.Dcc,
                CvSnapshots = [new DecoderCvSnapshot { Name = "Current", Values = [new DecoderCvValue { Number = 29, Value = 6 }] }]
            }
        };
        var project = new Project { Locomotives = [locomotive] };
        var viewModel = TestRollingStockPages.CreateManagement(
            detector.Object,
            Mock.Of<ISolutionSession>(),
            filePicker: picker.Object);
        viewModel.SetContext(project, locomotive);

        try
        {
            await viewModel.ExportPassportCommand.ExecuteAsync(null);
            await viewModel.ExportLatestCvSnapshotCommand.ExecuteAsync(null);

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(passportPath), Does.Contain("&lt;Depot&gt;"));
                Assert.That(File.ReadAllText(cvPath), Does.Contain("\"number\": 29"));
                Assert.That(viewModel.OperationStatus, Is.EqualTo("CV backup exported."));
            });
        }
        finally
        {
            File.Delete(passportPath);
            File.Delete(cvPath);
        }
    }

    [Test]
    public async Task ImportCvSnapshot_ValidatesBeforeAddingToProfile()
    {
        var detector = new Mock<IDigitalAddressConflictDetector>();
        detector.Setup(candidate => candidate.Detect(It.IsAny<Project>()))
            .Returns(new DigitalAddressConflictReport([], []));
        var path = Path.Combine(Path.GetTempPath(), $"cv-import-{Guid.NewGuid():N}.json");
        var cvService = new DecoderCvService();
        await File.WriteAllTextAsync(path, cvService.Export(new DecoderCvSnapshot
        {
            Name = "Imported",
            Values = [new DecoderCvValue { Number = 1, Value = 7 }]
        }));
        var picker = new Mock<IFilePickerService>();
        picker.Setup(candidate => candidate.BrowseForJsonFileAsync()).ReturnsAsync(path);
        var locomotive = new Locomotive();
        var project = new Project { Locomotives = [locomotive] };
        var sessionMock = new Mock<ISolutionSession>();
        sessionMock.SetupGet(candidate => candidate.Solution).Returns(new Solution { Projects = [project] });
        var viewModel = TestRollingStockPages.CreateManagement(
            detector.Object,
            sessionMock.Object,
            decoderCvService: cvService,
            filePicker: picker.Object);
        viewModel.SetContext(project, locomotive);

        try
        {
            await viewModel.ImportCvSnapshotCommand.ExecuteAsync(null);

            Assert.Multiple(() =>
            {
                Assert.That(locomotive.Decoder!.CvSnapshots.Single().Name, Is.EqualTo("Imported"));
                Assert.That(viewModel.Passport!.DecoderSnapshotCount, Is.EqualTo(1));
                Assert.That(viewModel.OperationStatus, Is.EqualTo("CV backup imported."));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ImportCvSnapshot_DoesNotCreateDecoder_WhenImportIsInvalid()
    {
        var detector = new Mock<IDigitalAddressConflictDetector>();
        detector.Setup(candidate => candidate.Detect(It.IsAny<Project>()))
            .Returns(new DigitalAddressConflictReport([], []));
        var path = Path.Combine(Path.GetTempPath(), $"cv-import-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, "{\"name\":\"Invalid\",\"values\":[{\"number\":1,\"value\":7},{\"number\":1,\"value\":8}]}");
        var picker = new Mock<IFilePickerService>();
        picker.Setup(candidate => candidate.BrowseForJsonFileAsync()).ReturnsAsync(path);
        var projectContext = new Mock<ISolutionSession>();
        var locomotive = new Locomotive();
        var viewModel = TestRollingStockPages.CreateManagement(
            detector.Object,
            projectContext.Object,
            filePicker: picker.Object);
        viewModel.SetContext(new Project { Locomotives = [locomotive] }, locomotive);

        try
        {
            await viewModel.ImportCvSnapshotCommand.ExecuteAsync(null);

            Assert.Multiple(() =>
            {
                Assert.That(locomotive.Decoder, Is.Null);
                Assert.That(viewModel.OperationStatus, Does.StartWith("CV import failed:"));
            });
            projectContext.Verify(candidate => candidate.SaveSolutionInternalAsync(), Times.Never);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ImportCvSnapshot_ReportsSaveFailureHonestly_WhenImportAlreadyApplied()
    {
        var detector = new Mock<IDigitalAddressConflictDetector>();
        detector.Setup(candidate => candidate.Detect(It.IsAny<Project>()))
            .Returns(new DigitalAddressConflictReport([], []));
        var path = Path.Combine(Path.GetTempPath(), $"cv-import-{Guid.NewGuid():N}.json");
        var cvService = new DecoderCvService();
        await File.WriteAllTextAsync(path, cvService.Export(new DecoderCvSnapshot
        {
            Name = "Imported",
            Values = [new DecoderCvValue { Number = 1, Value = 7 }]
        })).ConfigureAwait(false);
        var picker = new Mock<IFilePickerService>();
        picker.Setup(candidate => candidate.BrowseForJsonFileAsync()).ReturnsAsync(path);
        var locomotive = new Locomotive();
        var project = new Project { Locomotives = [locomotive] };
        var sessionMock = new Mock<ISolutionSession>();
        sessionMock.SetupGet(candidate => candidate.Solution).Returns(new Solution { Projects = [project] });
        sessionMock.Setup(candidate => candidate.SaveSolutionInternalAsync())
            .ThrowsAsync(new IOException("disk full"));
        var viewModel = TestRollingStockPages.CreateManagement(
            detector.Object,
            sessionMock.Object,
            decoderCvService: cvService,
            filePicker: picker.Object);
        viewModel.SetContext(project, locomotive);

        try
        {
            await viewModel.ImportCvSnapshotCommand.ExecuteAsync(null).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(locomotive.Decoder!.CvSnapshots.Single().Name, Is.EqualTo("Imported"));
                Assert.That(viewModel.OperationStatus, Does.StartWith("CV backup imported, but saving the solution failed"));
                Assert.That(viewModel.OperationStatus, Does.Not.Contain("CV import failed"));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
