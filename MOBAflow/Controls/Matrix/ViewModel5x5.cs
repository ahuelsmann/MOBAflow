// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Controls.Matrix;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Media;
using Moba.SharedUI.Appearance;
using Moba.SharedUI.Interface;
using Moba.Domain;

public partial class ViewModel5x5 : ObservableObject
{
    private const uint DefaultSelectedColorArgb = 0xFFFF0000;

    private static readonly string[] CellPropertyNames =
    [
        nameof(Cell11), nameof(Cell12), nameof(Cell13), nameof(Cell14), nameof(Cell15),
        nameof(Cell21), nameof(Cell22), nameof(Cell23), nameof(Cell24), nameof(Cell25),
        nameof(Cell31), nameof(Cell32), nameof(Cell33), nameof(Cell34), nameof(Cell35),
        nameof(Cell41), nameof(Cell42), nameof(Cell43), nameof(Cell44), nameof(Cell45),
        nameof(Cell51), nameof(Cell52), nameof(Cell53), nameof(Cell54), nameof(Cell55)
    ];

    private readonly LedMatrix5x5State state = new();
    private readonly SolidColorBrush?[] cellBrushes = new SolidColorBrush?[MatrixImage.CellCount];
    private SolidColorBrush? selectedColorBrush;
    private uint selectedColorArgb = DefaultSelectedColorArgb;

    public Guid Id { get; set; } = Guid.NewGuid();

    [ObservableProperty] private string name = string.Empty;

    public uint SelectedColorArgb
    {
        get => selectedColorArgb;
        set
        {
            if (SetProperty(ref selectedColorArgb, value))
            {
                selectedColorBrush = null;
                OnPropertyChanged(nameof(SelectedColorBrush));
            }
        }
    }

    public SolidColorBrush SelectedColorBrush
    {
        get => selectedColorBrush ??= FromArgb(selectedColorArgb);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            selectedColorArgb = ToArgb(value.Color);
            selectedColorBrush = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedColorArgb));
        }
    }

    public IRelayCommand<ViewModel5x5?>? DeleteCommand { get; set; }

    public Func<string, ISolutionHistoryScope?>? EditScopeFactory { get; set; }

    public SolidColorBrush Cell11 => GetCellBrush(0);
    public SolidColorBrush Cell12 => GetCellBrush(1);
    public SolidColorBrush Cell13 => GetCellBrush(2);
    public SolidColorBrush Cell14 => GetCellBrush(3);
    public SolidColorBrush Cell15 => GetCellBrush(4);

    public SolidColorBrush Cell21 => GetCellBrush(5);
    public SolidColorBrush Cell22 => GetCellBrush(6);
    public SolidColorBrush Cell23 => GetCellBrush(7);
    public SolidColorBrush Cell24 => GetCellBrush(8);
    public SolidColorBrush Cell25 => GetCellBrush(9);

    public SolidColorBrush Cell31 => GetCellBrush(10);
    public SolidColorBrush Cell32 => GetCellBrush(11);
    public SolidColorBrush Cell33 => GetCellBrush(12);
    public SolidColorBrush Cell34 => GetCellBrush(13);
    public SolidColorBrush Cell35 => GetCellBrush(14);

    public SolidColorBrush Cell41 => GetCellBrush(15);
    public SolidColorBrush Cell42 => GetCellBrush(16);
    public SolidColorBrush Cell43 => GetCellBrush(17);
    public SolidColorBrush Cell44 => GetCellBrush(18);
    public SolidColorBrush Cell45 => GetCellBrush(19);

    public SolidColorBrush Cell51 => GetCellBrush(20);
    public SolidColorBrush Cell52 => GetCellBrush(21);
    public SolidColorBrush Cell53 => GetCellBrush(22);
    public SolidColorBrush Cell54 => GetCellBrush(23);
    public SolidColorBrush Cell55 => GetCellBrush(24);

    /// <summary>Opens a grouped history scope for pointer drag strokes when connected to a session.</summary>
    public ISolutionHistoryScope? BeginEditScope(string description) => EditScopeFactory?.Invoke(description);

    /// <summary>
    /// Gets the current brush of a specific cell by index (0-24).
    /// </summary>
    public SolidColorBrush GetCellBrush(int index)
    {
        if (!LedMatrix5x5State.IsValidIndex(index))
        {
            return FromArgb(LedMatrix5x5State.OffColorArgb);
        }

        return cellBrushes[index] ??= FromArgb(state.GetCellColorArgb(index));
    }

    /// <summary>
    /// Sets the color of a specific cell by index (0-24).
    /// </summary>
    public void SetCellColor(int index, SolidColorBrush brush)
    {
        ArgumentNullException.ThrowIfNull(brush);
        var argb = ToArgb(brush.Color);
        if (!LedMatrix5x5State.IsValidIndex(index) || state.GetCellColorArgb(index) == argb)
        {
            return;
        }

        if (!state.SetCellColorArgb(index, argb))
        {
            return;
        }

        cellBrushes[index] = brush;
        OnPropertyChanged(CellPropertyNames[index]);
    }

    public void ClearCellColor(int index)
    {
        SetCellColorArgb(index, LedMatrix5x5State.OffColorArgb);
    }

    [RelayCommand]
    private void PaintCell(int cellIndex)
    {
        if (cellIndex >= 0 && cellIndex < MatrixImage.CellCount)
        {
            SetCellColorArgb(cellIndex, SelectedColorArgb);
        }
    }

    [RelayCommand]
    private void ClearCell(int cellIndex)
    {
        ClearCellColor(cellIndex);
    }

    public uint GetCellColorArgb(int index)
    {
        return state.GetCellColorArgb(index);
    }

    public MatrixImage ToModel()
    {
        return new MatrixImage
        {
            Id = Id,
            Name = Name,
            Cells = Enumerable.Range(0, MatrixImage.CellCount)
                .Select(GetCellColorArgb)
                .ToList()
        };
    }

    public static ViewModel5x5 FromModel(MatrixImage model)
    {
        ArgumentNullException.ThrowIfNull(model);
        model.NormalizeCells();

        var viewModel = new ViewModel5x5
        {
            Id = model.Id,
            Name = model.Name
        };

        for (var i = 0; i < MatrixImage.CellCount; i++)
        {
            viewModel.SetCellColorArgb(i, model.Cells[i]);
        }

        return viewModel;
    }

    public void SetCellColorArgb(int index, uint argb)
    {
        if (!LedMatrix5x5State.IsValidIndex(index) || state.GetCellColorArgb(index) == argb)
        {
            return;
        }

        if (!state.SetCellColorArgb(index, argb))
        {
            return;
        }

        cellBrushes[index] = null;
        OnPropertyChanged(CellPropertyNames[index]);
    }

    internal static bool TryGetCellIndex(string? propertyName, out int index)
    {
        if (propertyName is { Length: 6 } && propertyName.StartsWith("Cell", StringComparison.Ordinal))
        {
            index = Array.IndexOf(CellPropertyNames, propertyName);
            return index >= 0;
        }

        index = -1;
        return false;
    }

    private static uint ToArgb(Windows.UI.Color color)
    {
        return ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
    }

    private static SolidColorBrush FromArgb(uint argb)
    {
        var a = (byte)(argb >> 24);
        var r = (byte)(argb >> 16);
        var g = (byte)(argb >> 8);
        var b = (byte)argb;
        return new SolidColorBrush(Windows.UI.Color.FromArgb(a, r, g, b));
    }
}
