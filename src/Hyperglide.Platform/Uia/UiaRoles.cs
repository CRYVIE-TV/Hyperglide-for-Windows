using Interop.UIAutomationClient;
namespace Hyperglide.Platform;

/// <summary>The properties a role is worked out from.</summary>
internal readonly record struct UiaTraits(int ControlType, string AriaRole = "", string ClassName = "", string AutomationId = "", bool Password = false, bool Toggle = false, bool Value = false,
    bool ReadOnly = false, bool Expandable = false, bool Invoke = false, bool Focusable = false, bool Heading = false, bool IsDialog = false, bool Named = false, double Height = 0, bool Web = false);

/// <summary>UI Automation control types, patterns and ARIA roles → the AX names the rest of the code uses.</summary>
internal static class UiaRoles
{
    public static (string Role, string? Subrole) Map(UiaTraits t)
    {
        var aria = t.AriaRole.Split(' ', 2)[0].ToLowerInvariant();
        if (aria is "dialog" or "alertdialog" || t.IsDialog) return (t.ControlType == UIA_ControlTypeIds.UIA_WindowControlTypeId && aria.Length == 0 ? "AXDialog" : "AXGroup", "AXDialog");
        if (aria == "switch") return ("AXSwitch", "AXSwitch");
        if (t.AutomationId == "SystemMenuBar") return ("AXSplitter", null); // The title bar's window menu, not the app's.
        switch (t.ControlType)
        {
            case UIA_ControlTypeIds.UIA_TextControlTypeId or UIA_ControlTypeIds.UIA_CustomControlTypeId when t.ClassName == "TermControl": return ("AXTextArea", null);
            case UIA_ControlTypeIds.UIA_ButtonControlTypeId:
                if (t.AutomationId is "Close" or "Minimize" or "Maximize" or "Restore" or "Minimize-Restore" or "Maximize-Restore")
                    return ("AXButton", t.AutomationId == "Close" ? "AXCloseButton" : t.AutomationId.StartsWith("Min") ? "AXMinimizeButton" : "AXZoomButton");
                if (t.Toggle) return ("AXCheckBox", "AXToggle");
                return (t.Expandable ? "AXPopUpButton" : "AXButton", null);
            case UIA_ControlTypeIds.UIA_SplitButtonControlTypeId: return ("AXMenuButton", null);
            case UIA_ControlTypeIds.UIA_CheckBoxControlTypeId: return ("AXCheckBox", null);
            case UIA_ControlTypeIds.UIA_RadioButtonControlTypeId: return ("AXRadioButton", null);
            case UIA_ControlTypeIds.UIA_ComboBoxControlTypeId: return (t.Value && !t.ReadOnly ? "AXComboBox" : "AXPopUpButton", null);
            case UIA_ControlTypeIds.UIA_EditControlTypeId:
                if (t.Password) return ("AXSecureTextField", null);
                if (aria == "searchbox" || t.ClassName is "SearchBox" || t.AutomationId is "SearchBox" or "SearchEditBox") return ("AXTextField", "AXSearchField");
                return (t.Height > 60 ? "AXTextArea" : "AXTextField", null);
            case UIA_ControlTypeIds.UIA_DocumentControlTypeId:
                if (t.Password) return ("AXSecureTextField", null);
                // A page is a read-only document; an editable one (contenteditable, Notepad, Word) takes text.
                return t.Web && (t.ReadOnly || aria is "" or "document") ? ("AXWebArea", null) : ("AXTextArea", null);
            case UIA_ControlTypeIds.UIA_HyperlinkControlTypeId: return ("AXLink", null);
            case UIA_ControlTypeIds.UIA_TextControlTypeId: return (t.Heading || aria == "heading" ? "AXHeading" : "AXStaticText", null);
            case UIA_ControlTypeIds.UIA_ImageControlTypeId: return (t.Invoke && t.Focusable && t.Named ? "AXButton" : "AXImage", null);
            case UIA_ControlTypeIds.UIA_ListControlTypeId: return ("AXList", null);
            case UIA_ControlTypeIds.UIA_ListItemControlTypeId: return (t.Toggle ? "AXCheckBox" : "AXRow", null);
            case UIA_ControlTypeIds.UIA_DataItemControlTypeId: return ("AXRow", null);
            case UIA_ControlTypeIds.UIA_TreeControlTypeId: return ("AXOutline", null);
            case UIA_ControlTypeIds.UIA_TreeItemControlTypeId: return ("AXRow", "AXOutlineRow");
            case UIA_ControlTypeIds.UIA_DataGridControlTypeId or UIA_ControlTypeIds.UIA_TableControlTypeId: return ("AXTable", null);
            case UIA_ControlTypeIds.UIA_HeaderItemControlTypeId: return (t.Invoke ? "AXButton" : "AXCell", null);
            case UIA_ControlTypeIds.UIA_MenuControlTypeId: return ("AXMenu", null);
            case UIA_ControlTypeIds.UIA_MenuBarControlTypeId: return ("AXMenuBar", null);
            case UIA_ControlTypeIds.UIA_MenuItemControlTypeId: return ("AXMenuItem", null);
            case UIA_ControlTypeIds.UIA_TabControlTypeId: return ("AXTabGroup", null);
            case UIA_ControlTypeIds.UIA_TabItemControlTypeId: return ("AXTab", null);
            case UIA_ControlTypeIds.UIA_SliderControlTypeId: return ("AXSlider", null);
            case UIA_ControlTypeIds.UIA_SpinnerControlTypeId: return ("AXIncrementor", null);
            case UIA_ControlTypeIds.UIA_ProgressBarControlTypeId: return ("AXProgressIndicator", null);
            case UIA_ControlTypeIds.UIA_ScrollBarControlTypeId: return ("AXScrollBar", null);
            case UIA_ControlTypeIds.UIA_ThumbControlTypeId or UIA_ControlTypeIds.UIA_SeparatorControlTypeId: return ("AXSplitter", null);
            case UIA_ControlTypeIds.UIA_ToolTipControlTypeId: return ("AXHelpTag", null);
            case UIA_ControlTypeIds.UIA_ToolBarControlTypeId or UIA_ControlTypeIds.UIA_AppBarControlTypeId: return ("AXToolbar", null);
            case UIA_ControlTypeIds.UIA_WindowControlTypeId: return ("AXWindow", null);
        }
        if (aria is "searchbox" or "textbox") return t.Password ? ("AXSecureTextField", null) : ("AXTextField", aria == "searchbox" ? "AXSearchField" : null);
        if (t.Heading || aria == "heading") return ("AXHeading", null);
        if (t.ClassName is "Popup" or "FlyoutPresenter" or "TeachingTip") return ("AXPopover", null);
        if (t.ClassName is "ScrollViewer") return ("AXScrollArea", null);
        // A clickable <div>, or a custom-drawn control.
        if (t.Invoke && t.Focusable && t.Named) return ("AXButton", null);
        if (t.Toggle && t.Named) return ("AXCheckBox", "AXToggle");
        return ("AXGroup", null);
    }
}
