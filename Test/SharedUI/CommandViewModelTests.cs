// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Moba.Backend.Service;
using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.ViewModel;
using Moba.SharedUI.ViewModel.Action;
using Moba.Test.Helpers;

/// <summary>Editor rules for drive commands: the fields are authoritative, the bytes are only a preview (#578).</summary>
[TestFixture]
internal static class CommandViewModelTests
{
    private static readonly WorkflowEffectPlanner Planner = new();

    private static CommandViewModel Create(CommandActionPayload payload) =>
        new(new WorkflowAction { Name = "Drive", Number = 2, Type = ActionType.Command, Command = payload });

    [Test]
    public static void FactoryCommand_WritesEncoding2AndIsNotSendableUntilAnAddressIsEntered()
    {
        var workflow = new WorkflowViewModel(new Workflow(), TestViewModelServices.Default);
        workflow.AddActionCommand.Execute(ActionType.Command);
        var command = (CommandViewModel)workflow.Actions[0];
        var payload = command.ToWorkflowAction().Command!;

        var plan = Planner.Plan(command.ToWorkflowAction());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(payload.Encoding, Is.EqualTo(2));
            Assert.That(payload.BytesBase64, Is.Null, "no sendable placeholder bytes");
            Assert.That(plan.Request, Is.Null);
            Assert.That(plan.Issues[0].FieldPath, Is.EqualTo("command.address"));
            Assert.That(command.IsLegacyEncoding, Is.False);
            Assert.That(command.StateMessage, Does.Contain("address"));
        }
    }

    [Test]
    public static void EditingFields_WritesTheFieldsAndThePlannerBuildsTheSpecBytesFromThem()
    {
        var command = Create(new CommandActionPayload { Encoding = 2 });

        command.Address = 3;
        command.Speed = 50;
        command.Direction = "Forward";
        var forward = Planner.Plan(command.ToWorkflowAction());
        var hexForward = command.BytesHex;
        command.Direction = "Backward";
        var backward = Planner.Plan(command.ToWorkflowAction());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.ToWorkflowAction().Command!.BytesBase64, Is.Null, "the editor does not store derived bytes");
            Assert.That(hexForward, Is.EqualTo("0A 00 40 00 E4 13 00 03 B3 47"));
            Assert.That(command.BytesHex, Is.EqualTo("0A 00 40 00 E4 13 00 03 33 C7"));
            Assert.That(((Moba.Backend.Interface.WorkflowCommandEffectRequest)forward.Request!).Bytes.ToArray()[8], Is.EqualTo(0xB3));
            Assert.That(((Moba.Backend.Interface.WorkflowCommandEffectRequest)backward.Request!).Bytes.ToArray()[8], Is.EqualTo(0x33));
            Assert.That(command.ParameterSummary, Is.EqualTo("Addr 3 · Speed 50 · Backward"));
        }
    }

    [TestCase(10000)]
    [TestCase(-1)]
    public static void Address_OutOfRange_IsRejectedAndKeepsTheStoredValue(int value)
    {
        var command = Create(new CommandActionPayload { Encoding = 2, Address = 3, Speed = 1, Direction = "Forward" });

        command.Address = value;

        Assert.That((command.Address, command.ToWorkflowAction().Command!.Address), Is.EqualTo((3, (int?)3)));
    }

    [Test]
    public static void Address_Zero_ClearsTheAddressSoTheActionIsBlocked()
    {
        var command = Create(new CommandActionPayload { Encoding = 2, Address = 3, Speed = 1, Direction = "Forward" });

        command.Address = 0;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.ToWorkflowAction().Command!.Address, Is.Null);
            Assert.That(Planner.Plan(command.ToWorkflowAction()).Request, Is.Null);
        }
    }

    [TestCase(127)]
    [TestCase(-1)]
    public static void Speed_OutOfRange_IsRejectedAndKeepsTheStoredValue(int value)
    {
        var command = Create(new CommandActionPayload { Encoding = 2, Address = 3, Speed = 10, Direction = "Forward" });

        command.Speed = value;

        Assert.That((command.Speed, command.ToWorkflowAction().Command!.Speed), Is.EqualTo((10, (int?)10)));
    }

    [Test]
    public static void Direction_UnknownText_IsRejected()
    {
        var command = Create(new CommandActionPayload { Encoding = 2, Address = 3, Speed = 10, Direction = "Forward" });

        command.Direction = "Sideways";

        Assert.That(command.ToWorkflowAction().Command!.Direction, Is.EqualTo("Forward"));
    }

    [Test]
    public static void LegacyDriveAction_IsFlaggedShowsNoDirectionAndStaysBlockedUntilConfirmed()
    {
        var legacyBytes = Convert.ToBase64String([0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0x00, 0x03, 0x33, 0xC7]);
        var command = Create(new CommandActionPayload { Address = 3, Speed = 50, Direction = "Forward", BytesBase64 = legacyBytes });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.IsLegacyEncoding, Is.True);
            Assert.That(command.DisplayDirection, Is.Null, "the old direction is not trustworthy and must not look selected");
            Assert.That(command.BytesHex, Is.Empty);
            Assert.That(command.StateMessage, Does.Contain("Drive").And.Contain("2").And.Contain("direction"));
            Assert.That(Planner.Plan(command.ToWorkflowAction()).Request, Is.Null);
        }

        command.ConfirmDirection("Backward");

        var plan = Planner.Plan(command.ToWorkflowAction());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.IsLegacyEncoding, Is.False);
            Assert.That(command.DisplayDirection, Is.EqualTo("Backward"));
            Assert.That(command.ToWorkflowAction().Command!.Encoding, Is.EqualTo(2));
            Assert.That(command.BytesHex, Is.EqualTo("0A 00 40 00 E4 13 00 03 33 C7"));
            Assert.That(plan.IsValid, Is.True);
        }
    }

    [Test]
    public static void ConfirmDirection_UnknownDirection_ChangesNothing()
    {
        var command = Create(new CommandActionPayload { Address = 3, Speed = 50, Direction = "Forward" });

        command.ConfirmDirection("Sideways");

        Assert.That((command.IsLegacyEncoding, command.ToWorkflowAction().Command!.Encoding), Is.EqualTo((true, (int?)null)));
    }

    [Test]
    public static void LegacyDriveFrameWithoutAddressField_IsAlsoLegacy()
    {
        var bytes = Convert.ToBase64String([0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0x00, 0x00, 0x80, 0x77]);

        Assert.That(Create(new CommandActionPayload { BytesBase64 = bytes }).IsLegacyEncoding, Is.True);
    }

    [Test]
    public static void RawNonDriveCommand_IsNotLegacyAndShowsItsStoredBytes()
    {
        var command = Create(new CommandActionPayload { BytesBase64 = Convert.ToBase64String([0x04, 0x00, 0x85, 0x00]) });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.IsLegacyEncoding, Is.False);
            Assert.That(command.BytesHex, Is.EqualTo("04 00 85 00"));
            Assert.That(Planner.Plan(command.ToWorkflowAction()).IsValid, Is.True);
        }
    }

    [Test]
    public static void Encoding2Command_WithLegacyStoredBytes_ShowsTheBytesBuiltFromTheFields()
    {
        var stale = Convert.ToBase64String([0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0x00, 0x03, 0x33, 0xC7]);
        var command = Create(new CommandActionPayload { Encoding = 2, Address = 1000, Speed = 0, Direction = "Forward", BytesBase64 = stale });

        Assert.That(command.BytesHex, Is.EqualTo("0A 00 40 00 E4 13 C3 E8 80 5C"));
    }

    [Test]
    public static void EncodingOtherThan2_ShowsNotSupportedAndNoPreview()
    {
        var command = Create(new CommandActionPayload { Encoding = 3, Address = 3, Speed = 1, Direction = "Forward" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.IsLegacyEncoding, Is.False);
            Assert.That(command.StateMessage, Does.Contain("3").And.Contain("not supported"));
            Assert.That(command.HasFieldProblem, Is.True);
            Assert.That(command.BytesHex, Is.Empty);
            Assert.That(Planner.Plan(command.ToWorkflowAction()).Request, Is.Null);
        }
    }

    [Test]
    public static void StateMessages_UsePlainWordsInsteadOfEncodingJargon()
    {
        var legacy = Create(new CommandActionPayload { Address = 3, Speed = 50, Direction = "Forward" });
        var unsupported = Create(new CommandActionPayload { Encoding = 3, BytesBase64 = "AQID" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(legacy.StateMessage, Does.Contain("older format").And.Not.Contain("encoding"));
            Assert.That(unsupported.StateMessage, Does.Contain("Command format 3 is not supported").And.Not.Contain("encoding"));
        }
    }

    [Test]
    public static void EncodingOtherThan2_WithoutAddress_ShowsNotSupportedAndIsNotSent()
    {
        var command = Create(new CommandActionPayload { Encoding = 3, BytesBase64 = "AQID" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.StateMessage, Does.Contain("3").And.Contain("not supported"));
            Assert.That(command.BytesHex, Is.Empty);
            Assert.That(Planner.Plan(command.ToWorkflowAction()).Request, Is.Null);
        }
    }

    [Test]
    public static void ConfirmDirection_ClearsTheStoredLegacyBytes()
    {
        var legacy = Convert.ToBase64String([0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0x00, 0x03, 0x33, 0xC7]);
        var command = Create(new CommandActionPayload { Address = 3, Speed = 50, Direction = "Forward", BytesBase64 = legacy });

        command.ConfirmDirection("Forward");

        Assert.That(command.ToWorkflowAction().Command!.BytesBase64, Is.Null);
    }

    [Test]
    public static void EnteringAnAddressOnAPlaceholderCommand_StartsAFreshEncoding2ActionWithoutAskingToConfirm()
    {
        var command = Create(new CommandActionPayload { BytesBase64 = Convert.ToBase64String([0x00]) });

        command.Address = 3;

        var payload = command.ToWorkflowAction().Command!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.IsLegacyEncoding, Is.False);
            Assert.That((payload.Encoding, payload.Address, payload.BytesBase64), Is.EqualTo(((int?)2, (int?)3, (string?)null)));
            Assert.That(command.StateMessage, Does.Contain("Forward or Backward").And.Not.Contain("confirm"));
            Assert.That(Planner.Plan(command.ToWorkflowAction()).Request, Is.Null, "no direction chosen yet");
        }
    }

    [Test]
    public static void EnteringAnAddressOnARawNonDriveCommandWithoutEncoding_ReplacesTheBytes()
    {
        var command = Create(new CommandActionPayload { BytesBase64 = Convert.ToBase64String([0x04, 0x00, 0x85, 0x00]) });

        command.Address = 7;

        Assert.That((command.ToWorkflowAction().Command!.Encoding, command.BytesHex), Is.EqualTo(((int?)2, string.Empty)));
    }

    [TestCase("00", TestName = "{m}(RawIncompleteFrame_PlaceholderByte_ShowsTheNotCompleteMessage)")]
    [TestCase("08 00 10 00", TestName = "{m}(RawIncompleteFrame_LengthPastTheEnd_ShowsTheNotCompleteMessage)")]
    [TestCase("04 00 10 00 FF", TestName = "{m}(RawIncompleteFrame_TrailingJunk_ShowsTheNotCompleteMessage)")]
    public static void RawIncompleteFrame_WithoutEncodingOrAddress_ShowsAWarningAndIsNotSent(string hex)
    {
        var command = Create(new CommandActionPayload { BytesBase64 = Convert.ToBase64String(Convert.FromHexString(hex.Replace(" ", string.Empty, StringComparison.Ordinal))) });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.IsLegacyEncoding, Is.False);
            Assert.That(command.HasStateMessage, Is.True);
            Assert.That(command.HasFieldProblem, Is.True);
            Assert.That(command.StateMessage, Does.Contain("incomplete").And.Contain("not sent").And.Contain("DCC address").And.Contain("delete"));
            Assert.That(command.StateMessage, Does.Not.Contain("replace").And.Not.Contain("edit the bytes"), "the editor cannot change raw bytes");
            Assert.That(Planner.Plan(command.ToWorkflowAction()).Request, Is.Null);
        }
    }

    [TestCase("04 00 10 00", TestName = "{m}(RawCompleteFrame_SingleFrame_ShowsNoMessage)")]
    [TestCase("04 00 10 00 04 00 1A 00", TestName = "{m}(RawCompleteFrame_TwoFrames_ShowsNoMessage)")]
    public static void RawCompleteFrame_ShowsNoWarning(string hex)
    {
        var command = Create(new CommandActionPayload { BytesBase64 = Convert.ToBase64String(Convert.FromHexString(hex.Replace(" ", string.Empty, StringComparison.Ordinal))) });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.StateMessage, Is.Empty);
            Assert.That(command.HasFieldProblem, Is.False);
            Assert.That(Planner.Plan(command.ToWorkflowAction()).Request, Is.Not.Null);
        }
    }

    [TestCase(null, TestName = "{m}(RawNoBytes_ShowsNoRawFrameMessage)")]
    [TestCase("", TestName = "{m}(RawEmptyBase64_ShowsNoRawFrameMessage)")]
    [TestCase("!!!", TestName = "{m}(RawUndecodableBase64_ShowsNoRawFrameMessage)")]
    public static void RawEmptyOrUndecodableBytes_LeaveThePlannerMessageToTheValidator(string? base64)
    {
        var command = Create(new CommandActionPayload { BytesBase64 = base64 });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.StateMessage, Is.Empty);
            Assert.That(Planner.Plan(command.ToWorkflowAction()).Issues[0].Message, Does.Contain("non-empty Base64"));
        }
    }

    [Test]
    public static void RawIncompleteFrame_EnteringAnAddress_SwitchesToTheDrivePathAndClearsTheRawWarning()
    {
        var command = Create(new CommandActionPayload { BytesBase64 = Convert.ToBase64String([0x00]) });
        Assert.That(command.StateMessage, Does.Contain("incomplete"));

        command.Address = 3;

        var payload = command.ToWorkflowAction().Command!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That((payload.Encoding, payload.Address, payload.BytesBase64), Is.EqualTo(((int?)2, (int?)3, (string?)null)));
            Assert.That(command.StateMessage, Does.Not.Contain("incomplete"));
            Assert.That(command.StateMessage, Does.Contain("Forward or Backward"));
        }
    }

    [Test]
    public static void RawIncompleteFrame_DoesNotOverrideTheOlderMessages()
    {
        var unsupported = Create(new CommandActionPayload { Encoding = 3, BytesBase64 = Convert.ToBase64String([0x00]) });
        var legacy = Create(new CommandActionPayload { Address = 3, BytesBase64 = Convert.ToBase64String([0x00]) });
        var drive = Create(new CommandActionPayload { Encoding = 2, Address = 3, Speed = 0, Direction = "Forward", BytesBase64 = Convert.ToBase64String([0x00]) });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unsupported.StateMessage, Does.Contain("not supported").And.Not.Contain("incomplete"));
            Assert.That(legacy.StateMessage, Does.Contain("older format").And.Not.Contain("incomplete"));
            Assert.That(drive.StateMessage, Is.Empty);
        }
    }
}
