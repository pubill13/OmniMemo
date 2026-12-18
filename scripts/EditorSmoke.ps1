# AvalonEdit owns the ValuePattern, but the nested text area owns keyboard focus.
function Test-EditorFocus($editor) {
    $focused=[System.Windows.Automation.AutomationElement]::FocusedElement
    $walker=[System.Windows.Automation.TreeWalker]::RawViewWalker
    for($node=$focused; $null -ne $node -and $node.Current.ProcessId -eq $process.Id; $node=$walker.GetParent($node)) {
        if([System.Windows.Automation.Automation]::Compare($node,$editor)) { return $true }
    }
    return $false
}

function Set-EditorFocus($note) {
    $editor=Named $note '메모 내용'
    if (!$editor -or $note.Current.ProcessId -ne $process.Id) { throw 'No editor in test note' }
    [void][HotkeySmokeNative]::SetForegroundWindow([IntPtr]$note.Current.NativeWindowHandle)
    Start-Sleep -Milliseconds 150
    if (!(Test-EditorFocus $editor)) {
        $rect=$editor.Current.BoundingRectangle
        $x=[int]($rect.Left+$rect.Width/2)
        $y=[int]($rect.Top+$rect.Height/2)
        $hit=[System.Windows.Automation.AutomationElement]::FromPoint([System.Windows.Point]::new($x,$y))
        if($hit.Current.ProcessId -ne $process.Id -or [HotkeySmokeNative]::GetForegroundWindow() -ne [IntPtr]$note.Current.NativeWindowHandle) {
            throw 'Refusing input outside the isolated test note'
        }
        [void][HotkeySmokeNative]::SetCursorPos($x,$y)
        [HotkeySmokeNative]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
        [HotkeySmokeNative]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
    }
    [void](Wait-For {Test-EditorFocus $editor} 'AvalonEdit keyboard focus')
}
