// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.ViewModel.Action;

using Backend.Protocol;

using CommunityToolkit.Mvvm.Input;

using Domain;
using Domain.Enum;

using System.Windows.Input;

/// <summary>
/// ViewModel for Z21 Command actions (loco control).
/// Address, speed step and direction are the authoritative data; the bytes shown to the user are built from them
/// with the backend encoder and are never stored. Actions saved before the encoding marker existed
/// (<see cref="IsLegacyEncoding"/>) are not sent until the direction has been confirmed.
/// </summary>
public sealed class CommandViewModel : WorkflowActionViewModel
{
    /// <summary>Encoding marker written by the editor: address, speed and direction are authoritative.</summary>
    public const int SpecEncoding = 2;

    private const string Forward = "Forward";
    private const string Backward = "Backward";

    /// <summary>
    /// Initializes a new instance of the <see cref="CommandViewModel"/> class for the given workflow action.
    /// </summary>
    /// <param name="action">The underlying workflow action that defines this Z21 locomotive command.</param>
    public CommandViewModel(WorkflowAction action) : base(action, ActionType.Command)
    {
        action.Command ??= new CommandActionPayload();
        ConfirmForwardCommand = new RelayCommand(() => ConfirmDirection(Forward));
        ConfirmBackwardCommand = new RelayCommand(() => ConfirmDirection(Backward));
    }

    private CommandActionPayload Cmd => UnderlyingAction.Command ??= new CommandActionPayload();

    /// <summary>Available direction values for ComboBox binding.</summary>
    public static string[] DirectionValues { get; } = [Forward, Backward];

    /// <summary>Gets the command that confirms "Forward" for a legacy action.</summary>
    public ICommand ConfirmForwardCommand { get; }

    /// <summary>Gets the command that confirms "Backward" for a legacy action.</summary>
    public ICommand ConfirmBackwardCommand { get; }

    /// <summary>
    /// Locomotive address 1..9999; 0 means "not set". Values outside 0..9999 are rejected.
    /// </summary>
    public int Address
    {
        get => Cmd.Address ?? 0;
        set
        {
            if (value is < 0 or > 9999)
            {
                OnPropertyChanged(nameof(Address));
                return;
            }

            if (Address == value)
                return;

            using var scope = BeginEditScope("Edit address");
            if (value != 0 && Cmd.Encoding == null && !IsLegacyEncoding)
            {
                // A placeholder or raw command without a drive frame: the address starts a fresh drive action,
                // so the stored bytes (never a trustworthy direction) are dropped instead of asking to confirm one.
                Encoding = SpecEncoding;
                BytesBase64 = null;
            }

            Cmd.Address = value == 0 ? null : value;
            OnPropertyChanged(nameof(Address));
            RaiseDerived();
            scope?.Complete();
        }
    }

    /// <summary>Speed step 0..126 (0 = stop). Values outside the range are rejected.</summary>
    public int Speed
    {
        get => Cmd.Speed ?? 0;
        set
        {
            if (value is < 0 or > 126)
            {
                OnPropertyChanged(nameof(Speed));
                return;
            }

            if (Speed == value)
                return;

            using var scope = BeginEditScope("Edit speed");
            Cmd.Speed = value;
            OnPropertyChanged(nameof(Speed));
            RaiseDerived();
            scope?.Complete();
        }
    }

    /// <summary>
    /// Stored direction ("Forward" or "Backward"), or <see langword="null"/> when none is stored. For a legacy action
    /// this is the old, unconfirmed value; use <see cref="DisplayDirection"/> for the selection shown to the user.
    /// Other text is rejected.
    /// </summary>
    public string? Direction
    {
        get => Canonical(Cmd.Direction);
        set
        {
            var canonical = Canonical(value);
            if (value != null && canonical == null)
            {
                OnPropertyChanged(nameof(Direction));
                return;
            }

            if (Direction == canonical)
                return;

            using var scope = BeginEditScope("Edit direction");
            Cmd.Direction = canonical;
            OnPropertyChanged(nameof(Direction));
            RaiseDerived();
            scope?.Complete();
        }
    }

    /// <summary>Encoding marker of the payload (see <see cref="SpecEncoding"/>); <see langword="null"/> for legacy actions.</summary>
    public int? Encoding
    {
        get => Cmd.Encoding;
        set
        {
            if (Cmd.Encoding == value)
                return;

            using var scope = BeginEditScope("Edit command encoding");
            Cmd.Encoding = value;
            OnPropertyChanged(nameof(Encoding));
            RaiseDerived();
            scope?.Complete();
        }
    }

    /// <summary>
    /// Stored raw bytes of the payload (Base64). The setter stays public only because the solution history tracks
    /// public writable properties and restores them on undo; no editor control binds to it, and only the editor's own
    /// conversion steps (confirm direction, address on a placeholder) change it.
    /// </summary>
    public string? BytesBase64
    {
        get => Cmd.BytesBase64;
        set
        {
            if (Cmd.BytesBase64 == value)
                return;

            using var scope = BeginEditScope("Edit command bytes");
            Cmd.BytesBase64 = value;
            OnPropertyChanged(nameof(BytesBase64));
            RaiseDerived();
            scope?.Complete();
        }
    }

    /// <summary>
    /// Gets whether this is a drive action saved before the encoding marker existed: its direction is unconfirmed
    /// and it is not sent until <see cref="ConfirmDirection"/> has been used.
    /// </summary>
    public bool IsLegacyEncoding =>
        Cmd.Encoding == null &&
        (Cmd.Address.HasValue || HasDriveFrameShape(StoredBytes()));

    /// <summary>Gets the direction to show as selected: <see langword="null"/> while the direction is unconfirmed.</summary>
    public string? DisplayDirection
    {
        get => IsLegacyEncoding ? null : Direction;
        set
        {
            // The editor selection edits the real direction; clearing the selection or editing a legacy action does nothing.
            if (value != null && !IsLegacyEncoding)
                Direction = value;
        }
    }

    /// <summary>Gets whether the direction input is enabled; address and speed stay editable for a legacy action.</summary>
    public bool CanEditDirection => !IsLegacyEncoding;

    /// <summary>
    /// Gets the hexadecimal preview of the command, for example "0A 00 40 00 E4 13 00 03 B3 47". Drive commands
    /// show the bytes built from the fields; legacy drive actions show nothing; other commands show their stored bytes.
    /// </summary>
    public string BytesHex
    {
        get
        {
            if (Cmd.Encoding is { } encoding && encoding != SpecEncoding)
                return string.Empty;
            if (Cmd.Encoding == SpecEncoding)
                return TryBuildDriveBytes(out var bytes) ? FormatHex(bytes) : string.Empty;

            return IsLegacyEncoding ? string.Empty : FormatHex(StoredBytes());
        }
    }

    /// <summary>
    /// Gets the message the editor shows above the fields (what is wrong and what to do), or an empty string.
    /// </summary>
    public string StateMessage
    {
        get
        {
            if (IsLegacyEncoding)
            {
                return $"Drive action \"{Name}\" (step {Number}) was saved in an older format, so its direction is unconfirmed. " +
                       "It is not sent and blocks its workflow until you confirm the direction below.";
            }

            if (Cmd.Encoding is { } encoding && encoding != SpecEncoding)
                return $"Command format {encoding} is not supported by this version, so the command is not sent.";
            if (Cmd.Encoding != SpecEncoding)
            {
                // Same conditions as the planner's raw branch (no encoding, no address, no drive shape): the legacy
                // drive message above already covers an address or a drive-shaped frame. Empty or undecodable bytes
                // keep the planner's own message.
                var stored = StoredBytes();
                return stored.Length > 0 && !Z21Command.IsCompleteFrameSequence(stored)
                    ? "This Z21 command is incomplete, so it is not sent and blocks this workflow. " +
                      "Enter a DCC address to turn it into a drive command, or delete this action."
                    : string.Empty;
            }

            if (Cmd.Address is not { } address || address < 1 || address > 9999)
                return "Enter a locomotive address from 1 to 9999. Until then this command is not sent.";
            if (Cmd.Speed is { } speed && (speed < 0 || speed > 126))
                return "The speed step must be from 0 to 126. Until then this command is not sent.";
            if (Direction == null)
                return "Choose Forward or Backward. Until then this command is not sent.";

            return string.Empty;
        }
    }

    /// <summary>Gets whether <see cref="StateMessage"/> has text to show.</summary>
    public bool HasStateMessage => StateMessage.Length > 0;

    /// <summary>Gets whether a current-encoding action has a missing or invalid field to point out.</summary>
    public bool HasFieldProblem => !IsLegacyEncoding && HasStateMessage;

    /// <inheritdoc />
    public override string ParameterSummary =>
        $"Addr {Address} · Speed {Speed} · {(IsLegacyEncoding ? "direction unconfirmed" : Direction ?? "no direction")}";

    /// <summary>
    /// Confirms the direction of a legacy action: stores the direction and the encoding marker in one history step.
    /// Unknown direction text changes nothing.
    /// </summary>
    /// <param name="direction">"Forward" or "Backward".</param>
    public void ConfirmDirection(string direction)
    {
        var canonical = Canonical(direction);
        if (canonical == null)
            return;

        using var scope = BeginEditScope("Confirm direction");
        Encoding = SpecEncoding;
        Direction = canonical;
        BytesBase64 = null;
        scope?.Complete();
    }

    /// <summary>Returns a short description of the command for debugging and UI display.</summary>
    public override string ToString() => !string.IsNullOrEmpty(Name) ? $"{Name} (Command)" : $"Command - Addr:{Address} Speed:{Speed} Dir:{Direction}";

    private void RaiseDerived()
    {
        OnPropertyChanged(nameof(IsLegacyEncoding));
        OnPropertyChanged(nameof(DisplayDirection));
        OnPropertyChanged(nameof(CanEditDirection));
        OnPropertyChanged(nameof(BytesHex));
        OnPropertyChanged(nameof(StateMessage));
        OnPropertyChanged(nameof(HasStateMessage));
        OnPropertyChanged(nameof(HasFieldProblem));
        OnPropertyChanged(nameof(ParameterSummary));
    }

    private bool TryBuildDriveBytes(out byte[] bytes)
    {
        bytes = [];
        if (Cmd.Address is not { } address || address < 1 || address > 9999)
            return false;

        var step = Cmd.Speed ?? 0;
        if (step < 0 || step > 126 || Direction is not { } direction)
            return false;

        bytes = Z21Command.BuildSetLocoDrive(address, step, direction == Forward);
        return true;
    }

    private byte[] StoredBytes()
    {
        var base64 = Cmd.BytesBase64;
        if (string.IsNullOrEmpty(base64))
            return [];
        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return [];
        }
    }

    private static bool HasDriveFrameShape(byte[] bytes) => Z21Command.HasSetLocoDriveFrameShape(bytes);

    private static string FormatHex(byte[] bytes) => string.Join(' ', bytes.Select(value => value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));

    private static string? Canonical(string? value) =>
        string.Equals(value, Forward, StringComparison.OrdinalIgnoreCase) ? Forward
        : string.Equals(value, Backward, StringComparison.OrdinalIgnoreCase) ? Backward
        : null;
}
