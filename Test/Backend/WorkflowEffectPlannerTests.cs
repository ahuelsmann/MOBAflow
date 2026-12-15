// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Interface;
using Moba.Backend.Protocol;
using Moba.Backend.Service;
using Moba.Domain;
using Moba.Domain.Enum;
using System.Text.Json;

[TestFixture]
internal sealed class WorkflowEffectPlannerTests
{
    private readonly WorkflowEffectPlanner _planner = new();

    [TestCase(ActionType.Command)]
    [TestCase(ActionType.Audio)]
    [TestCase(ActionType.Announcement)]
    [TestCase(ActionType.ExecuteScript)]
    [TestCase(ActionType.SelectSignalAspect)]
    [TestCase(ActionType.TrainDestinationDisplay)]
    [TestCase(ActionType.ChangeJourneyStop)]
    public void Plan_MissingPayload_HasNoExecutableRequest(ActionType type)
    {
        var result = _planner.Plan(new WorkflowAction { Type = type });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Effect, Is.Null);
        }
    }

    [Test]
    public void Plan_ScriptRequest_RemainsPrivateWhenPlanIsSerializedOrFormatted()
    {
        var action = new WorkflowAction
        {
            Type = ActionType.ExecuteScript,
            PowerShell = new() { ScriptPath = "private-marker/script.ps1", Arguments = "argument-marker" }
        };
        var result = _planner.Plan(action);
        var request = (WorkflowScriptEffectRequest)result.Request!;
        var json = JsonSerializer.Serialize(result);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(request.ScriptPath, Is.EqualTo(action.PowerShell.ScriptPath));
            Assert.That(request.Arguments, Is.EqualTo(action.PowerShell.Arguments));
            Assert.That(json, Does.Not.Contain("private-marker").And.Not.Contain("argument-marker").And.Not.Contain("Request"));
            Assert.That(request.ToString(), Does.Not.Contain("private-marker").And.Not.Contain("argument-marker"));
        }
    }

    [Test]
    public void Plan_InvalidSignalReference_HasNoExecutableRequest()
    {
        var result = _planner.Plan(new WorkflowAction
        {
            Type = ActionType.SelectSignalAspect,
            SelectSignalAspect = new() { BaseAddress = 201, MultiplexerArticleNumber = "unknown" }
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Request, Is.Null);
        }
    }

    [TestCaseSource(nameof(SupportedActions))]
    public void Plan_SupportedAction_ReturnsSanitizedEffect(
        WorkflowAction action,
        WorkflowEffectCategory expectedCategory,
        string expectedResourceKey)
    {
        // Act
        var result = _planner.Plan(action);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsValid, Is.True);
            Assert.That(result.Issues, Is.Empty);
            Assert.That(result.Effect, Is.Not.Null);
            Assert.That(result.Effect!.Category, Is.EqualTo(expectedCategory));
            Assert.That(result.Effect.Resources, Has.Count.EqualTo(1));
            Assert.That(result.Effect.Resources[0].Key, Is.EqualTo(expectedResourceKey));
            Assert.That(result.Effect.Resources[0].Access, Is.EqualTo(WorkflowResourceAccess.ExclusiveWrite));
            if (action.Type == ActionType.ChangeJourneyStop)
                Assert.That(result.Request, Is.Null, "Stop transitions stay in shared domain logic.");
            else if (action.Type == ActionType.Announcement)
                Assert.That(result.Request, Is.Null, "Announcement requests need the invocation's station context.");
            else
                Assert.That(result.Request!.ActionId, Is.EqualTo(action.Id));
        });
    }

    [Test]
    public void Plan_InvalidTypedPayload_ReturnsFieldSpecificIssueWithoutEffect()
    {
        // Arrange
        var action = new WorkflowAction
        {
            Type = ActionType.ChangeJourneyStop,
            ChangeJourneyStop = new ChangeJourneyStopActionPayload
            {
                MoveToNextStop = false,
                TargetStationId = null
            }
        };

        // Act
        var result = _planner.Plan(action);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Effect, Is.Null);
            Assert.That(result.Issues, Has.Count.EqualTo(1));
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("changeJourneyStop.targetStationId"));
        });
    }

    [Test]
    public void Plan_UnsupportedAction_ReturnsValidationIssueWithoutInvokingEffects()
    {
        // Act
        var result = _planner.Plan(new WorkflowAction { Type = ActionType.Matrix });

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Effect, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("type"));
        });
    }

    private static byte[] DriveBytes(int address, int step, bool forward) => Z21Command.BuildSetLocoDrive(address, step, forward);

    private static WorkflowAction Drive(CommandActionPayload payload) =>
        new() { Type = ActionType.Command, Command = payload };

    [TestCase(3, 50, "Forward", "0A 00 40 00 E4 13 00 03 B3 47")]
    [TestCase(3, 50, "forward", "0A 00 40 00 E4 13 00 03 B3 47")]
    [TestCase(3, 50, "Backward", "0A 00 40 00 E4 13 00 03 33 C7")]
    [TestCase(3, 50, "BACKWARD", "0A 00 40 00 E4 13 00 03 33 C7")]
    [TestCase(3, 0, "Forward", "0A 00 40 00 E4 13 00 03 80 74")]
    [TestCase(1000, 0, "Forward", "0A 00 40 00 E4 13 C3 E8 80 5C")]
    [TestCase(9999, 0, "Forward", "0A 00 40 00 E4 13 E7 0F 80 9F")]
    [TestCase(3, 126, "Forward", "0A 00 40 00 E4 13 00 03 FF 0B")]
    public void Plan_DriveWithSpecEncoding_BuildsBytesFromSemanticFields(int address, int speed, string direction, string expectedHex)
    {
        var result = _planner.Plan(Drive(new CommandActionPayload { Encoding = 2, Address = address, Speed = speed, Direction = direction }));

        var expected = expectedHex.Split(' ').Select(part => Convert.ToByte(part, 16)).ToArray();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.True);
            Assert.That(((WorkflowCommandEffectRequest)result.Request!).Bytes.ToArray(), Is.EqualTo(expected));
        }
    }

    [Test]
    public void Plan_DriveWithSpecEncoding_IgnoresStoredBytesAndDefaultsMissingSpeedToZero()
    {
        var stale = Convert.ToBase64String(DriveBytes(3, 50, false));

        var result = _planner.Plan(Drive(new CommandActionPayload { Encoding = 2, Address = 3, Direction = "Forward", BytesBase64 = stale }));

        Assert.That(((WorkflowCommandEffectRequest)result.Request!).Bytes.ToArray(), Is.EqualTo(DriveBytes(3, 0, true)));
    }

    [Test]
    public void Plan_DriveWithSpecEncodingAndNoDirection_IsInvalidInsteadOfInventingForward()
    {
        var result = _planner.Plan(Drive(new CommandActionPayload { Encoding = 2, Address = 3, Speed = 10 }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.direction"));
        }
    }

    [TestCase("0A 00 40 00 E4 13 00 00 80 77", TestName = "{m}(Plan_HeaderShapedDriveFrameWithAddressZero_IsBlocked)")]
    [TestCase("0A 00 40 00 E4 13 27 10 80 40", TestName = "{m}(Plan_HeaderShapedDriveFrameWithAddress10000_IsBlocked)")]
    [TestCase("0A 00 40 00 E4 13 00 03 B3 00", TestName = "{m}(Plan_HeaderShapedDriveFrameWithBadChecksum_IsBlocked)")]
    [TestCase("0A 00 40 00 E4 12 00 03 B3 46", TestName = "{m}(Plan_HeaderShapedDriveFrameWith28StepMode_IsBlocked)")]
    public void Plan_HeaderShapedDriveFrameWithoutAddressField_IsBlockedAndNothingIsSent(string hex)
    {
        var frame = hex.Split(' ').Select(part => Convert.ToByte(part, 16)).ToArray();

        var result = _planner.Plan(Drive(new CommandActionPayload { BytesBase64 = Convert.ToBase64String(frame) }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.encoding"));
        }
    }

    [TestCase(0, 0, "Forward", "command.address")]
    [TestCase(10000, 0, "Forward", "command.address")]
    [TestCase(3, -1, "Forward", "command.speed")]
    [TestCase(3, 127, "Forward", "command.speed")]
    [TestCase(3, 10, "Sideways", "command.direction")]
    [TestCase(3, 10, "", "command.direction")]
    [TestCase(3, 10, " Forward", "command.direction")]
    public void Plan_DriveWithSpecEncodingOutOfRange_IsInvalidWithoutRequest(int address, int speed, string direction, string field)
    {
        var result = _planner.Plan(Drive(new CommandActionPayload { Encoding = 2, Address = address, Speed = speed, Direction = direction }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo(field));
        }
    }

    [Test]
    public void Plan_DriveFrameBytesWithSpecEncodingButNoAddress_IsInvalid()
    {
        var bytes = Convert.ToBase64String(DriveBytes(3, 50, true));

        var result = _planner.Plan(Drive(new CommandActionPayload { Encoding = 2, BytesBase64 = bytes }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.address"));
        }
    }

    [Test]
    public void Plan_UnsupportedEncoding_IsInvalid()
    {
        var result = _planner.Plan(Drive(new CommandActionPayload { Encoding = 3, Address = 3, Speed = 1, Direction = "Forward" }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.encoding"));
        }
    }

    [Test]
    public void Plan_LegacyDriveWithAddress_IsInvalidUntilDirectionIsConfirmed()
    {
        var legacyBytes = new byte[] { 0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0x00, 0x03, 0x33, 0xC7 };
        var result = _planner.Plan(Drive(new CommandActionPayload
        {
            Address = 3,
            Speed = 50,
            Direction = "Forward",
            BytesBase64 = Convert.ToBase64String(legacyBytes)
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.encoding"));
            Assert.That(result.Issues[0].Message, Does.Contain("older format"));
        }
    }

    [Test]
    public void Plan_LegacyDriveFrameWithoutAddress_IsInvalid()
    {
        var bytes = Convert.ToBase64String(DriveBytes(1000, 10, true));

        var result = _planner.Plan(Drive(new CommandActionPayload { BytesBase64 = bytes }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.encoding"));
        }
    }

    [Test]
    public void Plan_RawNonDriveFrame_WithoutEncoding_PassesThroughUnchanged()
    {
        var result = _planner.Plan(Drive(new CommandActionPayload { BytesBase64 = "BAAQAA==" }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.True);
            Assert.That(((WorkflowCommandEffectRequest)result.Request!).Bytes.ToArray(), Is.EqualTo(new byte[] { 0x04, 0x00, 0x10, 0x00 }));
        }
    }

    [TestCase(3, "AQID", TestName = "{m}(Plan_UnsupportedEncodingWithRawBytesAndNoAddress_IsBlocked)")]
    [TestCase(0, "AA==", TestName = "{m}(Plan_EncodingZeroWithPlaceholderByte_IsBlocked)")]
    public void Plan_UnsupportedEncodingWithoutAddress_IsBlockedAndNothingIsSent(int encoding, string base64)
    {
        var result = _planner.Plan(Drive(new CommandActionPayload { Encoding = encoding, BytesBase64 = base64 }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.encoding"));
        }
    }

    [TestCase("AA==", TestName = "{m}(Plan_Encoding2WithStoredPlaceholderByte_IsBlocked)")]
    [TestCase("AQID", TestName = "{m}(Plan_Encoding2WithStoredRawBytes_IsBlocked)")]
    public void Plan_Encoding2WithoutAddressButWithStoredNonDriveBytes_IsBlockedAndNothingIsSent(string base64)
    {
        var result = _planner.Plan(Drive(new CommandActionPayload { Encoding = 2, Speed = 0, Direction = "Forward", BytesBase64 = base64 }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.address"));
        }
    }

    [TestCase("04 00 10 00", TestName = "{m}(Plan_RawSingleCompleteFrame_IsSentUnchanged)")]
    [TestCase("04 00 10 00 04 00 1A 00", TestName = "{m}(Plan_RawTwoConcatenatedFrames_AreSentUnchanged)")]
    public void Plan_RawCompleteFrames_PassThroughByteForByte(string hex)
    {
        var frame = FrameTestData.Hex(hex);

        var result = _planner.Plan(Drive(new CommandActionPayload { BytesBase64 = Convert.ToBase64String(frame) }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.True);
            Assert.That(((WorkflowCommandEffectRequest)result.Request!).Bytes.ToArray(), Is.EqualTo(frame));
        }
    }

    [TestCase("03 00 10", TestName = "{m}(Plan_RawLengthBelowFour_IsBlocked)")]
    [TestCase("08 00 10 00", TestName = "{m}(Plan_RawLengthPastTheEnd_IsBlocked)")]
    [TestCase("04 00 10 00 FF", TestName = "{m}(Plan_RawTrailingJunk_IsBlocked)")]
    [TestCase("00 00 10 00", TestName = "{m}(Plan_RawLengthZero_IsBlocked)")]
    [TestCase("00", TestName = "{m}(Plan_RawSingleZeroByte_IsBlocked)")]
    [TestCase("0A 00 10 00 00", TestName = "{m}(Plan_RawFrameWhoseSumDoesNotMatch_IsBlocked)")]
    [TestCase("01 02 03", TestName = "{m}(Plan_RawOldPlaceholder_IsBlocked)")]
    public void Plan_RawIncompleteFrame_IsBlockedAndNothingIsSent(string hex)
    {
        var base64 = Convert.ToBase64String(FrameTestData.Hex(hex));

        var result = _planner.Plan(Drive(new CommandActionPayload { BytesBase64 = base64 }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues, Has.Count.EqualTo(1));
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.bytesBase64"));
            Assert.That(result.Issues[0].Message, Is.EqualTo("Command bytes must form a complete Z21 dataset sequence."));
        }
    }

    [TestCase("", TestName = "{m}(Plan_RawEmptyBase64_KeepsTheNonEmptyBytesMessage)")]
    [TestCase("   ", TestName = "{m}(Plan_RawWhitespaceBase64_KeepsTheNonEmptyBytesMessage)")]
    [TestCase("!!!", TestName = "{m}(Plan_RawUndecodableBase64_KeepsTheNonEmptyBytesMessage)")]
    public void Plan_RawEmptyOrUndecodableBytes_KeepTheExistingMessage(string base64)
    {
        var result = _planner.Plan(Drive(new CommandActionPayload { BytesBase64 = base64 }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.bytesBase64"));
            Assert.That(result.Issues[0].Message, Is.EqualTo("Command action requires non-empty Base64 command bytes."));
        }
    }

    [Test]
    public void Plan_RawFourByteFrameFollowedBy260ByteFrame_IsAcceptedAndPreservedExactly()
    {
        var packet = FrameTestData.LongSequence();

        var result = _planner.Plan(Drive(new CommandActionPayload { BytesBase64 = Convert.ToBase64String(packet) }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.True);
            Assert.That(((WorkflowCommandEffectRequest)result.Request!).Bytes.ToArray(), Is.EqualTo(packet));
        }
    }

    [Test]
    public void Plan_RawLongSequenceMissingItsLastByte_IsBlocked()
    {
        var packet = FrameTestData.LongSequence()[..^1];

        var result = _planner.Plan(Drive(new CommandActionPayload { BytesBase64 = Convert.ToBase64String(packet) }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Request, Is.Null);
            Assert.That(result.Issues[0].Message, Is.EqualTo("Command bytes must form a complete Z21 dataset sequence."));
        }
    }

    [Test]
    public void Plan_Encoding2WithAddress_IsUnaffectedByStoredIncompleteBytes()
    {
        var junk = Convert.ToBase64String([0x00]);

        var result = _planner.Plan(Drive(new CommandActionPayload { Encoding = 2, Address = 3, Speed = 50, Direction = "Forward", BytesBase64 = junk }));

        Assert.That(((WorkflowCommandEffectRequest)result.Request!).Bytes.ToArray(), Is.EqualTo(Z21Command.BuildSetLocoDrive(3, 50, forward: true)));
    }

    [Test]
    public void Plan_RawIncompleteFrameOnAnAddressedLegacyDrive_KeepsTheDirectionMessage()
    {
        var result = _planner.Plan(Drive(new CommandActionPayload { Address = 3, BytesBase64 = Convert.ToBase64String([0x00]) }));

        Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.encoding"));
    }

    [Test]
    public void Plan_RawFunctionFrame_PassesThroughUnchanged()
    {
        var frame = Z21Command.BuildSetLocoFunction(3, 1, true);

        var result = _planner.Plan(Drive(new CommandActionPayload { BytesBase64 = Convert.ToBase64String(frame) }));

        Assert.That(((WorkflowCommandEffectRequest)result.Request!).Bytes.ToArray(), Is.EqualTo(frame));
    }

    [Test]
    public void Plan_Encoding2WithoutAddressOrBytes_ReportsTheMissingAddress()
    {
        var result = _planner.Plan(Drive(new CommandActionPayload { Encoding = 2, Speed = 0, Direction = "Forward" }));

        Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.address"));
    }

    [Test]
    public void Plan_CommandWithoutBytesOrAddress_ReportsMissingBytes()
    {
        var result = _planner.Plan(Drive(new CommandActionPayload()));

        Assert.That(result.Issues[0].FieldPath, Is.EqualTo("command.bytesBase64"));
    }

    private static IEnumerable<TestCaseData> SupportedActions()
    {
        var displayId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        yield return new TestCaseData(
            new WorkflowAction
            {
                Type = ActionType.Command,
                Command = new CommandActionPayload { BytesBase64 = "BAAQAA==" }
            },
            WorkflowEffectCategory.CommandStation,
            "z21:command-station");
        yield return new TestCaseData(
            new WorkflowAction
            {
                Type = ActionType.Audio,
                Audio = new AudioActionPayload { FilePath = "gong.wav" }
            },
            WorkflowEffectCategory.AudioOutput,
            "audio-output:default");
        yield return new TestCaseData(
            new WorkflowAction
            {
                Type = ActionType.Announcement,
                Announcement = new AnnouncementActionPayload()
            },
            WorkflowEffectCategory.SpeechOutput,
            "audio-output:default");
        yield return new TestCaseData(
            new WorkflowAction
            {
                Type = ActionType.ExecuteScript,
                PowerShell = new PowerShellActionPayload { ScriptPath = "update.ps1" }
            },
            WorkflowEffectCategory.ScriptProcess,
            "process:powershell");
        yield return new TestCaseData(
            new WorkflowAction
            {
                Type = ActionType.SelectSignalAspect,
                SelectSignalAspect = new SelectSignalAspectActionPayload
                {
                    BaseAddress = 201,
                    MultiplexerArticleNumber = "5229",
                    SignalArticleNumber = "4046"
                }
            },
            WorkflowEffectCategory.Signal,
            "z21:turnout:201:0");
        yield return new TestCaseData(
            new WorkflowAction
            {
                Type = ActionType.TrainDestinationDisplay,
                TrainDestinationDisplay = new TrainDestinationDisplayActionPayload { DisplayDeviceId = displayId }
            },
            WorkflowEffectCategory.Display,
            $"display:{displayId:D}");
        yield return new TestCaseData(
            new WorkflowAction
            {
                Type = ActionType.ChangeJourneyStop,
                ChangeJourneyStop = new ChangeJourneyStopActionPayload { MoveToNextStop = true }
            },
            WorkflowEffectCategory.JourneyState,
            "journey:current");
    }
}
