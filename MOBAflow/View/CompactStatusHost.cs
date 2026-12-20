// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.MOBAflow.View;

using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

/// <summary>
/// A <see cref="ContentControl"/> that exposes a UI Automation peer so compact icon-only
/// status indicators expose live-region notifications, accessible names, and keyboard focus
/// when adjacent text labels collapse.
/// </summary>
internal sealed partial class CompactStatusHost : ContentControl
{
    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer()
    {
        return new CompactStatusHostAutomationPeer(this);
    }

    private sealed partial class CompactStatusHostAutomationPeer(CompactStatusHost owner)
        : FrameworkElementAutomationPeer(owner)
    {
        /// <inheritdoc />
        protected override AutomationControlType GetAutomationControlTypeCore()
        {
            return AutomationControlType.Text;
        }
    }
}
