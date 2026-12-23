param(
    [Parameter(Mandatory)] [string] $App,
    [Parameter(Mandatory)] [string] $Out,
    [string] $WinApp,
    # Keep the app's windows on a display other than the primary one, so a run doesn't cover the screen in use.
    # The run still takes the keyboard focus and the mouse pointer while it clicks, drags, and types.
    [switch] $OffPrimary,
    # Where the app's main window opens, as "x,y,width,height" in pixels of the whole desktop (APP_WINDOW):
    # it is there from the start and not activated, where -OffPrimary moves it after it has shown.
    [string] $Window
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$winappCli = if ($WinApp) {
    (Resolve-Path -LiteralPath $WinApp -ErrorAction Stop).Path
} else {
    (Get-Command winapp -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
}
$exe = Join-Path $App 'OpenBoard.exe'
$command = Join-Path $App 'bin/openboard.exe'
foreach ($file in $exe, $command) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing published file: $file" }
}
$script:failures = @()
$script:shot = 0

Add-Type -Namespace OpenBoardTests -Name Window -MemberDefinition @'
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool ShowWindowAsync(System.IntPtr window, int command);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, System.UIntPtr dwExtraInfo);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool SetWindowPos(System.IntPtr window, System.IntPtr after, int x, int y, int width, int height, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    public static extern System.IntPtr FindWindow(string className, string title);
'@
$script:otherDisplay = if ($OffPrimary) {
    Add-Type -AssemblyName System.Windows.Forms
    [Windows.Forms.Screen]::AllScreens | Where-Object { -not $_.Primary } | Select-Object -First 1
}

function Move-OffPrimary([IntPtr] $window, [int] $width = 1100, [int] $height = 720) {
    if (-not $script:otherDisplay -or $window -eq [IntPtr]::Zero) { return }
    $area = $script:otherDisplay.WorkingArea
    # 0x14: keep the z-order and don't activate.
    [OpenBoardTests.Window]::SetWindowPos($window, [IntPtr]::Zero, $area.X + 20, $area.Y + 20,
        [Math]::Min($width, $area.Width - 40), [Math]::Min($height, $area.Height - 40), 0x14) | Out-Null
}

function Invoke-WinApp {
    $ErrorActionPreference = 'Continue'
    $output = & $winappCli @args 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "winapp $($args -join ' ') failed:`n$output" }
    return $output
}

function Ui([string] $verb) { Invoke-WinApp ui $verb @args --app $script:appId }
function Wait([string] $selector, [int] $timeout = 10000) { Ui wait-for $selector --timeout $timeout | Out-Null }
function Gone([string] $selector, [int] $timeout = 10000) { Ui wait-for $selector --gone --timeout $timeout | Out-Null }
function Click([string] $selector) { Ui click $selector | Out-Null }
function Invoke-Ui([string] $selector) { Ui invoke $selector @args | Out-Null }
# get-property prints the element's own line too, and a new one each time: this is the Name alone.
function NameOf([string] $selector) {
    $out = (Ui get-property $selector --property Name) -join "`n"
    if ($out -match 'Name:[ \t]*(.*)') { $Matches[1].Trim() } else { '' }
}
function Keys([string] $keys) {
    if ($keys.StartsWith('ctrl+') -and $keys -ne 'ctrl+enter') {
        # The sidebar is built again when another process writes (the step before often does), and a
        # target found a moment earlier is then gone: once more after it has settled.
        try {
            Ui send-keys $keys --target 'spacebar-settings' --via send-input | Out-Null
        } catch {
            Start-Sleep -Milliseconds 1500
            Ui send-keys $keys --target 'spacebar-settings' --via send-input | Out-Null
        }
    } else {
        Ui send-keys $keys --via send-input | Out-Null
    }
    Start-Sleep -Milliseconds 400
}
function Set-UiValue([string] $selector, [string] $text) {
    Ui focus $selector | Out-Null
    Ui set-value $selector $text | Out-Null
}
function ShiftClick([string] $selector, [switch] $RightShift, [switch] $HoverFirst) {
    $vk = if ($RightShift) { [byte]0xA1 } else { [byte]0xA0 }
    $scan = if ($RightShift) { [byte]0x36 } else { [byte]0x2A }
    $flags = if ($RightShift) { [uint32]1 } else { [uint32]0 }
    Ui focus | Out-Null
    if ($HoverFirst) { Ui hover $selector | Out-Null; Start-Sleep -Milliseconds 120 }
    [OpenBoardTests.Window]::keybd_event($vk, $scan, $flags, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 120
    try {
        Click $selector
    } finally {
        [OpenBoardTests.Window]::keybd_event($vk, $scan, ($flags -bor 2), [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 120
    }
}

function Shot([string] $name, [switch] $Screen) {
    $script:shot++
    $file = Join-Path $Out ('{0}-{1:d2}-{2}.png' -f $script:theme, $script:shot, $name)
    Start-Sleep -Milliseconds 700
    if ($Screen -and $script:window) {
        Ui screenshot --window $script:window --capture-screen --output $file | Out-Null
    } else {
        Ui screenshot --output $file | Out-Null
    }
}

function Agent {
    $output = & $command --store $script:store @args 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "openboard $($args -join ' ') failed:`n$output" }
    return ($output | ConvertFrom-Json) | ForEach-Object { $_ }
}

function Step([string] $name, [scriptblock] $body) {
    try {
        & $body
        Write-Host "PASS $script:theme $name"
    } catch {
        Write-Host "FAIL $script:theme $name`n$($_.Exception.Message)"
        $script:failures += "$script:theme $name"
        $log = Join-Path (Split-Path $script:store) 'app.log'
        if (Test-Path $log) { Write-Host "--- app.log ---"; Get-Content $log -Tail 30 | Write-Host }
        try { Ui screenshot --output (Join-Path $Out ("{0}-fail-{1}.png" -f $script:theme, ($name -replace '\W', '-'))) | Out-Null } catch { }
        try { Keys 'esc'; Keys 'esc' } catch { }
    }
}

foreach ($theme in @('light', 'dark')) {
    if (Get-Process OpenBoard -ErrorAction SilentlyContinue) {
        throw 'Close the running OpenBoard app before starting UI tests.'
    }
    $script:theme = $theme
    $script:shot = 0
    $folder = Join-Path $env:TEMP "openboard-ui-$theme-$([Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $script:store = Join-Path $folder 'OpenBoard.sqlite'
    $env:APP_STORE = $script:store
    $env:APP_SEED = '1'
    $env:APP_SET = "appearance=$theme,launchPage=home"
    if ($Window) { $env:APP_WINDOW = $Window }
    $env:APP_PICK_FILE = Join-Path $folder 'export.json'
    # What the update check reads in a test run, in place of GitHub's newest release.
    $env:APP_UPDATE_FEED = Join-Path $folder 'release.json'
    $process = Start-Process -FilePath $exe -PassThru
    $script:appId = "$($process.Id)"
    $script:window = $null
    if ($script:otherDisplay) {
        for ($try = 0; $try -lt 150 -and $process.MainWindowHandle -eq [IntPtr]::Zero; $try++) {
            Start-Sleep -Milliseconds 200
            $process.Refresh()
        }
        Move-OffPrimary $process.MainWindowHandle
    }

    try {
        Wait 'home-greeting' 30000
        Wait 'home-deadlines'
        Wait 'home-task-WEB-4'
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            $script:window = $process.MainWindowHandle.ToInt64().ToString()
            [OpenBoardTests.Window]::ShowWindowAsync($process.MainWindowHandle, 3) | Out-Null
        }
        Shot 'home'
        Write-Host "PASS $theme launch shows Home"
    } catch {
        $log = Join-Path $folder 'app.log'
        if (Test-Path $log) { Get-Content $log -Tail 30 | Write-Host }
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        throw
    }

    Step 'home shows where every project stands' {
        foreach ($id in 'home-new-task', 'home-new-project', 'home-count-open', 'home-count-in-progress', 'home-count-due-week',
                'home-count-overdue', 'home-count-done-week', 'home-deadlines', 'home-in-progress', 'home-recent', 'home-done',
                'home-projects', 'home-up-next', 'home-project-WEB', 'home-project-READ', 'home-doing-WEB-7', 'home-next-WEB-4') {
            Wait $id
        }
        # The numbers are the command's counts: every open item, those in an In Progress lane, and
        # the one seeded item that is overdue.
        $items = @(Agent projects | ForEach-Object { Agent tasks $_.key })
        $doing = @($items | Where-Object status -eq 'doing').Count
        $expected = @{ 'home-count-open' = "Open: $($items.Count)"; 'home-count-in-progress' = "In progress: $doing"; 'home-count-overdue' = 'Overdue: 1' }
        foreach ($id in $expected.Keys) {
            $shown = (Ui get-property $id --property Name | Out-String).Trim()
            if ($shown -notmatch [regex]::Escape($expected[$id])) { throw "$id shows '$shown', expected '$($expected[$id])'" }
        }
        # What an agent adds is on top of Recent within a second, and gone again once it is deleted.
        $made = Agent add READ 'Home sees this at once'
        try {
            Wait "home-recent-$($made.id)"
        } finally {
            Agent delete $made.id --yes | Out-Null
        }
        Gone "home-recent-$($made.id)"
        Shot 'home-dashboard'
        # A row is a button: invoking it opens its item in its project with the task panel showing.
        # The panel is closed by its button (Esc only deselects from the board, and under 1100 px an
        # open panel hides the sidebar that Ctrl shortcuts are sent to); then Ctrl 0 comes back.
        Invoke-Ui 'home-next-WEB-4'
        Wait 'task-panel'
        Ui wait-for 'panel-id' --value 'WEB-4' --timeout 10000 | Out-Null
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
        Keys 'ctrl+0'
        Wait 'home-greeting'
        # A project tile opens the project's Work Items.
        Invoke-Ui 'home-project-READ'
        Wait 'board'
        Keys 'ctrl+0'
        Wait 'home-greeting'
    }

    Step 'project overview' {
        Invoke-Ui 'spacebar-project-WEB'
        Keys 'ctrl+1'
        Wait 'overview-stats'
        Shot 'overview'
        Wait 'overview-description'
        # A long description is cut with Show more, not scrolled in its card; a short one has no button.
        # Before the field is typed in: editing a description shows it whole.
        Gone 'overview-description-more' 3000
        $before = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        $short = if ($before.notes) { $before.notes } else { 'A short description.' }
        $long = (1..40 | ForEach-Object { "Paragraph $_ of a long description, long enough to take a line of its own." }) -join "`n`n"
        Agent project-edit WEB --notes $long | Out-Null
        Wait 'overview-description-more'
        $more = Ui get-property 'overview-description-more' --property Name
        if ($more -notmatch 'Show more') { throw "expected Show more, got: $more" }
        Shot 'overview-description-long'
        Invoke-Ui 'overview-description-more'
        Start-Sleep -Milliseconds 500
        $more = Ui get-property 'overview-description-more' --property Name
        if ($more -notmatch 'Show less') { throw "expected Show less, got: $more" }
        Shot 'overview-description-whole'
        Invoke-Ui 'overview-description-more'
        Start-Sleep -Milliseconds 500
        $more = Ui get-property 'overview-description-more' --property Name
        if ($more -notmatch 'Show more') { throw "expected Show more again, got: $more" }
        # By the keyboard: the button takes the focus, and Return presses it, both ways.
        Ui focus 'overview-description-more' | Out-Null
        Ui send-keys 'enter' --target 'overview-description-more' --via send-input | Out-Null
        Start-Sleep -Milliseconds 500
        if ((NameOf 'overview-description-more') -notmatch 'Show less') { throw 'Return on Show more did not show the whole description' }
        Ui send-keys 'enter' --target 'overview-description-more' --via send-input | Out-Null
        Start-Sleep -Milliseconds 500
        if ((NameOf 'overview-description-more') -notmatch 'Show more') { throw 'Return on Show less did not fold the description' }
        Agent project-edit WEB --notes $short | Out-Null
        Gone 'overview-description-more'
        Ui focus 'overview-description-input' | Out-Null
        Ui send-keys 'ctrl+end' --target 'overview-description-input' --via send-input | Out-Null
        Ui send-keys ' OB18 description' --target 'overview-description-input' --verbatim --via send-input | Out-Null
        Ui wait-for 'overview-description-input' --value 'OB18 description' --contains --timeout 10000 | Out-Null
        Start-Sleep -Seconds 4
        $described = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        if ($described.notes -notmatch 'OB18 description') { throw 'The project description was not saved after a pause in typing' }
        Shot 'overview-description'
    }

    Step 'sidebar modules show their progress' {
        # The ring is a drawing; its numbers are the row's help text.
        $progress = Ui get-property 'sidebar-module-Launch' --property HelpText
        if ($progress -notmatch '2 Done . 1 In Progress . 2 not started') { throw "Launch shows: $progress" }
    }

    Step 'sidebar: header, New work item, and pages with their counts' {
        foreach ($id in 'sidebar-project-switch', 'sidebar-project-name', 'sidebar-project-menu', 'sidebar-search', 'sidebar-hide',
                'sidebar-new-item', 'sidebar-home', 'sidebar-tab-overview', 'sidebar-tab-workItems', 'sidebar-tab-prototypes', 'sidebar-tab-modules',
                'sidebar-tab-labels', 'sidebar-section-modules', 'sidebar-section-labels', 'spacebar-settings', 'spacebar-new-project') {
            Wait $id
        }
        # The counts are the command's: open items, modules, labels.
        $web = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        $says = NameOf 'sidebar-tab-workItems'
        if ($says -notmatch "Work Items, $(@(Agent tasks WEB).Count) open") { throw "Work Items says: $says" }
        $says = NameOf 'sidebar-tab-modules'
        if ($says -notmatch "Modules, $(@($web.modules).Count)$") { throw "Modules says: $says" }
        $says = NameOf 'sidebar-tab-labels'
        if ($says -notmatch "Labels, $(@($web.labels).Count)$") { throw "Labels says: $says" }
        # The project's name opens the list of all projects.
        Invoke-Ui 'sidebar-project-switch'
        Wait 'project-list-filter'
        Keys 'esc'
        Gone 'project-list-filter'
        Invoke-Ui 'sidebar-search'
        Wait 'search-palette'
        Keys 'esc'
        Gone 'search-palette'
        # New work item opens the sheet; Cancel writes nothing.
        $before = @(Agent tasks WEB --all).Count
        Invoke-Ui 'sidebar-new-item'
        Wait 'task-sheet'
        Keys 'esc'
        Gone 'task-sheet'
        if (@(Agent tasks WEB --all).Count -ne $before) { throw 'closing the sheet wrote a work item' }
        # A section folds, stays folded, and unfolds.
        Invoke-Ui 'sidebar-section-modules'
        Gone 'sidebar-module-Launch'
        $says = Ui get-property 'sidebar-section-modules' --property Name
        if ($says -notmatch 'collapsed') { throw "the folded section says: $says" }
        Invoke-Ui 'sidebar-section-modules'
        Wait 'sidebar-module-Launch'
        Shot 'sidebar'
    }

    Step 'sidebar: progress by lane, and Up next' {
        # The bar's parts and the lane rows count what the command lists.
        $web = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        $all = @(Agent tasks WEB --all)
        $bar = Ui get-property 'sidebar-progress' --property Name
        foreach ($part in @('Done', 'done'), @('In Progress', 'doing'), @('To Do', 'todo'), @('Backlog', 'backlog')) {
            $expected = "$($part[0]) $(@($all | Where-Object status -eq $part[1]).Count)"
            if ($bar -notmatch [regex]::Escape($expected)) { throw "the progress bar says '$bar', expected $expected" }
        }
        foreach ($lane in $web.lanes) {
            $says = Ui get-property "sidebar-lane-$($lane.name)" --property Name
            $expected = "$($lane.name), $(@($all | Where-Object lane -eq $lane.name).Count)"
            if ($says -notmatch [regex]::Escape($expected)) { throw "the lane row says '$says', expected $expected" }
        }
        # A lane opens Work Items on that lane, as a filter with its own chip.
        Invoke-Ui 'sidebar-lane-In Progress'
        Wait 'filter-chip-lane'
        Shot 'sidebar-lane'
        Invoke-Ui 'filter-chip-remove-lane'
        Gone 'filter-chip-lane'
        # An item an agent is working on takes the card (the seed has one); else it is what the command gives.
        $held = @(Agent tasks WEB --session working)
        $says = NameOf 'sidebar-up-next'
        if ($held.Count -gt 0) {
            Wait 'sidebar-up-next-agent'
            $expected = "Working now: $($held[0].id) $($held[0].title)"
        } else {
            $next = Agent next WEB
            $expected = "Up next: $($next.id) $($next.title)"
        }
        if ($says -notmatch [regex]::Escape($expected)) { throw "the card says '$says', expected $expected" }
        Shot 'sidebar-up-next'
    }

    Step 'project tabs stay visible and switch projects' {
        Wait 'spacebar-project-tabs'
        foreach ($key in 'WEB', 'READ', 'HOME') {
            $tab = (Ui search "spacebar-project-$key" --json | ConvertFrom-Json).matches[0]
            if ($null -eq $tab) { throw "Missing project tab $key" }
        }
        Invoke-Ui 'spacebar-project-READ'
        Start-Sleep -Milliseconds 600
        $tabs = Ui inspect --json
        if ($tabs -notmatch 'READ') { throw 'The selected project key is missing' }
        Shot 'project-tabs'
        Invoke-Ui 'spacebar-project-WEB'
    }

    Step 'kanban board' {
        Keys 'ctrl+2'
        Wait 'board'
        Wait 'card-WEB-4'
        $tabTitle = Ui get-property 'project-tab-title' --property Name
        if ($tabTitle -notmatch 'Work Items') { throw "expected the tab to be named Work Items, got: $tabTitle" }
        Wait 'view-switcher'
        Wait 'work-item-count'
        Shot 'board'
        # Any lane folds to a strip and unfolds from it.
        Invoke-Ui 'lane-collapse-To Do'
        Wait 'lane-collapsed-To Do'
        Gone 'card-WEB-4'
        Shot 'board-lane-folded'
        Click 'lane-collapsed-To Do'
        Wait 'card-WEB-4'
        # A chip on a card changes its value in place.
        Invoke-Ui 'chip-priority-WEB-4'
        Invoke-Ui 'High' --type MenuItem
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-4).priority -ne 'high') { throw "the priority chip left WEB-4 at $((Agent show WEB-4).priority)" }
        Invoke-Ui 'chip-priority-WEB-4'
        Invoke-Ui 'Urgent' --type MenuItem
        Wait 'lane-new-task-To Do'
    }

    Step 'task panel details and history' {
        Invoke-Ui 'card-WEB-7'
        Wait 'task-panel'
        Ui wait-for 'panel-id' --value 'WEB-7' --timeout 10000 | Out-Null
        Wait 'panel-title'
        Shot 'task-panel'
        Invoke-Ui 'panel-tab-history'
        Wait 'panel-history'
        Shot 'task-history'
        Invoke-Ui 'panel-tab-details'
    }

    Step 'image attached by the command shows in the panel' {
        # A 1 by 1 PNG: the command copies it into the store's images folder, and the open panel
        # shows it on the next reload, without anything pasted in the app.
        $png = Join-Path $folder 'attached.png'
        [IO.File]::WriteAllBytes($png, [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=='))
        $added = Agent attach WEB-7 $png
        $name = $added.attachments[0].name
        if ($name -notmatch '^[0-9a-f]{32}\.png$') { throw "attach answered the name '$name'" }
        Wait 'screenshot-preview'
        Shot 'task-panel-image'
        $listed = @(Agent attachments WEB-7)
        if ($listed.Count -ne 1 -or $listed[0].media_type -ne 'image/png') { throw "attachments listed $($listed | ConvertTo-Json -Compress)" }
        Agent detach WEB-7 $name | Out-Null
        Gone 'screenshot-preview'
    }

    Step 'resize the task panel in both directions' {
        $before = (Ui search 'task-panel' --json | ConvertFrom-Json).matches[0]
        $grip = (Ui search 'panel-resize' --json | ConvertFrom-Json).matches[0]
        $y = [int]($grip.y + $grip.height / 2)
        # "--" ends the options: on a display left of the primary one x is negative and would read as an option.
        Invoke-WinApp ui drag --app $script:appId -- 'panel-resize' "$($grip.x - 64),$y" | Out-Null
        $wide = (Ui search 'task-panel' --json | ConvertFrom-Json).matches[0]
        if ($wide.width -le $before.width) { throw 'Dragging the panel edge left did not widen the panel' }
        $grip = (Ui search 'panel-resize' --json | ConvertFrom-Json).matches[0]
        Invoke-WinApp ui drag --app $script:appId -- 'panel-resize' "$($grip.x + 64),$y" | Out-Null
        $narrow = (Ui search 'task-panel' --json | ConvertFrom-Json).matches[0]
        if ($narrow.width -ge $wide.width) { throw 'Dragging the panel edge right did not narrow the panel' }
        Ui wait-for 'panel-id' --value 'WEB-7' --timeout 10000 | Out-Null
    }

    Step 'edit the title in the panel' {
        Invoke-Ui 'card-WEB-7'
        Invoke-Ui 'panel-tab-details'
        Ui wait-for 'panel-id' --value 'WEB-7' --timeout 10000 | Out-Null
        Set-UiValue 'panel-title' 'Write the About page, take two'
        Start-Sleep -Seconds 3
        $task = Agent show WEB-7
        if ($task.title -ne 'Write the About page, take two') { throw "title is '$($task.title)'" }
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
        Gone 'panel-resize'
    }

    Step 'expand and edit the task description' {
        Invoke-Ui 'card-WEB-7'
        Wait 'panel-expand'
        Invoke-Ui 'panel-expand'
        Wait 'sheet-description-frame'
        $frame = (Ui search 'sheet-description-frame' --json | ConvertFrom-Json).matches[0]
        Shot 'description-preview'
        # In the text, under the formatting toolbar at the top of the frame.
        Ui click --at "$($frame.x + 24),$($frame.y + $frame.height - 24)" | Out-Null
        Shot 'description-focused'
        Ui send-keys 'ctrl+end' --target 'sheet-description-input' --via send-input | Out-Null
        Ui send-keys ' OB3 test description' --target 'sheet-description-input' --verbatim --via send-input | Out-Null
        Ui wait-for 'sheet-description-input' --value 'OB3 test description' --contains --timeout 10000 | Out-Null
        Invoke-Ui 'Save'
        Gone 'task-sheet'
        if ((Agent show WEB-7).notes -notmatch 'OB3 test description') { throw 'Edited description was not saved' }
        Invoke-Ui 'panel-expand'
        Wait 'sheet-description-input'
        Ui focus 'sheet-description-input' | Out-Null
        Ui send-keys 'ctrl+end' --target 'sheet-description-input' --via send-input | Out-Null
        Ui send-keys ' OB3 keyboard edit' --target 'sheet-description-input' --verbatim --via send-input | Out-Null
        Ui wait-for 'sheet-description-input' --value 'OB3 keyboard edit' --contains --timeout 10000 | Out-Null
        Shot 'description-keyboard-focused'
        Invoke-Ui 'Save'
        Gone 'task-sheet'
        if ((Agent show WEB-7).notes -notmatch 'OB3 keyboard edit') { throw 'Keyboard-focused description edit was not saved' }
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
    }

    Step 'create a work item with the sheet' {
        Keys 'ctrl+n'
        Wait 'task-sheet'
        Set-UiValue 'sheet-title' 'Made by the UI test'
        Shot 'new-task-sheet' -Screen
        Keys 'ctrl+enter'
        Gone 'task-sheet'
        $found = Agent search 'Made by the UI test'
        if (@($found).Count -lt 1) { throw 'the new work item is not in the store' }
    }

    Step 'How to test saves from the panel and expanded sheet' {
        Invoke-Ui 'card-WEB-7'
        Wait 'panel-how-to-test'
        # The field is the Markdown editor, so it is typed in: Enter starts the next numbered item.
        Ui focus 'panel-how-to-test' | Out-Null
        Ui send-keys 'ctrl+a' --target 'panel-how-to-test' --via send-input | Out-Null
        Ui send-keys '1. Open the task' --target 'panel-how-to-test' --verbatim --via send-input | Out-Null
        Ui send-keys 'enter' --target 'panel-how-to-test' --via send-input | Out-Null
        Ui send-keys 'Check the result' --target 'panel-how-to-test' --verbatim --via send-input | Out-Null
        Ui wait-for 'panel-how-to-test' --value 'Check the result' --contains --timeout 10000 | Out-Null
        Start-Sleep -Seconds 3
        $plan = (Agent show WEB-7).how_to_test
        if ($plan -cne "1. Open the task`n2. Check the result") { throw "Panel test plan was not saved as a numbered list: $plan" }
        Invoke-Ui 'panel-expand'
        Wait 'sheet-how-to-test'
        Ui focus 'sheet-how-to-test' | Out-Null
        Ui send-keys 'ctrl+a' --target 'sheet-how-to-test' --via send-input | Out-Null
        Ui send-keys 'Expanded test plan' --target 'sheet-how-to-test' --verbatim --via send-input | Out-Null
        Ui wait-for 'sheet-how-to-test' --value 'Expanded test plan' --contains --timeout 10000 | Out-Null
        Invoke-Ui 'Save'
        Gone 'task-sheet'
        if ((Agent show WEB-7).how_to_test -cne 'Expanded test plan') { throw 'Sheet test plan was not saved' }
        Invoke-Ui 'panel-expand'
        Wait 'sheet-how-to-test'
        Ui focus 'sheet-how-to-test' | Out-Null
        Ui send-keys 'ctrl+a' --target 'sheet-how-to-test' --via send-input | Out-Null
        Ui send-keys 'Discard this' --target 'sheet-how-to-test' --verbatim --via send-input | Out-Null
        Ui wait-for 'sheet-how-to-test' --value 'Discard this' --contains --timeout 10000 | Out-Null
        Invoke-Ui 'Cancel'
        Gone 'task-sheet'
        if ((Agent show WEB-7).how_to_test -ne 'Expanded test plan') { throw 'Cancel saved the test plan' }
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
    }

    Step 'shift-click lane add opens full work item sheet' {
        # Plain click still opens inline entry with repeat entry and Escape close.
        # Use In Progress (1 card, visible even on 1024x768 CI displays) and lane headers at the top.
        Click 'lane-new-task-In Progress'
        Wait 'new-task-field-In Progress'
        Set-UiValue 'new-task-field-In Progress' 'Inline repeat task'
        Keys 'enter'
        Start-Sleep -Milliseconds 500
        Wait 'new-task-field-In Progress'
        Keys 'esc'
        Gone 'new-task-field-In Progress'
        $inlineCreated = @(@(Agent tasks WEB --status 'In Progress') | Where-Object { $_.title -eq 'Inline repeat task' })
        if ($inlineCreated.Count -ne 1) { throw 'inline repeat task was not created in In Progress' }

        # Accessible name on header add button retains the lane name.
        $headerName = Ui get-property 'lane-add-In Progress' --property Name
        if ($headerName -notmatch 'Add a task to In Progress') { throw "unexpected header name: $headerName" }

        # Left Shift-click on footer opens TaskSheet in target lane; Cancel writes nothing.
        $beforeCancel = @(Agent tasks WEB --all).Count
        ShiftClick 'lane-new-task-In Progress' -HoverFirst
        Wait 'task-sheet'
        $statusVal = Ui get-property 'sheet-status' --property Name
        if ($statusVal -notmatch 'In Progress') { throw "expected In Progress in sheet-status, got: $statusVal" }
        $focused = Ui get-focused
        if ($focused -notmatch 'sheet-title|sheettitle') { throw "expected sheet-title focused, got: $focused" }
        Keys 'esc'
        Gone 'task-sheet'
        if (@(Agent tasks WEB --all).Count -ne $beforeCancel) { throw 'canceling TaskSheet wrote a task' }

        # Right Shift-click on header opens TaskSheet with module filter context and creates one task.
        Invoke-Ui 'filters-button'
        Invoke-Ui 'Launch' --type RadioButton
        Keys 'esc'
        Wait 'filter-chip-module'
        ShiftClick 'lane-add-To Do' -RightShift
        Wait 'task-sheet'
        $statusVal = Ui get-property 'sheet-status' --property Name
        if ($statusVal -notmatch 'To Do') { throw "expected To Do in sheet-status, got: $statusVal" }
        $moduleVal = Ui get-property 'sheet-module' --property Name
        if ($moduleVal -notmatch 'Launch') { throw "expected Launch in sheet-module, got: $moduleVal" }
        Set-UiValue 'sheet-title' 'Shift-clicked detail task'
        Shot 'shift-click-task-sheet' -Screen
        Keys 'ctrl+enter'
        Gone 'task-sheet'
        $detailCreated = @(@(Agent tasks WEB --status 'To Do') | Where-Object { $_.title -eq 'Shift-clicked detail task' })
        if ($detailCreated.Count -ne 1) { throw "expected 1 created task in To Do, found $($detailCreated.Count)" }
        if ($detailCreated[0].module -ne 'Launch') { throw "expected Launch module, got '$($detailCreated[0].module)'" }
        Invoke-Ui 'filter-chip-remove-module'
        Gone 'filter-chip-module'

        # Non-empty inline draft is preserved when Shift-clicking another lane's add button.
        Click 'lane-new-task-In Progress'
        Wait 'new-task-field-In Progress'
        Set-UiValue 'new-task-field-In Progress' 'Preserved inline draft'
        ShiftClick 'lane-add-To Do' -HoverFirst
        Wait 'task-sheet'
        Keys 'esc'
        Gone 'task-sheet'
        $preserved = @(@(Agent tasks WEB --status 'In Progress') | Where-Object { $_.title -eq 'Preserved inline draft' })
        if ($preserved.Count -ne 1) { throw 'non-empty inline draft was not preserved' }

        # Explicit lane menu action works for Backlog and accessibility.
        Invoke-Ui 'lane-menu-Backlog'
        Invoke-Ui 'lane-new-task-details'
        Wait 'task-sheet'
        $statusVal = Ui get-property 'sheet-status' --property Name
        if ($statusVal -notmatch 'Backlog') { throw "expected Backlog in sheet-status, got: $statusVal" }
        Keys 'esc'
        Gone 'task-sheet'

        # Swimlane header Shift-click opens TaskSheet for that lane.
        Invoke-Ui 'display-menu'
        Invoke-Ui 'Swimlanes' --type MenuItem
        Invoke-Ui 'Label' --type MenuItem
        Start-Sleep -Milliseconds 400
        ShiftClick 'lane-add-In Progress' -HoverFirst
        Wait 'task-sheet'
        $statusVal = Ui get-property 'sheet-status' --property Name
        if ($statusVal -notmatch 'In Progress') { throw "expected In Progress in swimlane sheet-status, got: $statusVal" }
        Keys 'esc'
        Gone 'task-sheet'
        Invoke-Ui 'display-menu'
        Invoke-Ui 'Swimlanes' --type MenuItem
        Invoke-Ui 'None' --type MenuItem
        Start-Sleep -Milliseconds 400
    }

    Step 'drag a card to another lane' {
        Ui drag 'card-WEB-5' 'lane-In Progress' --dwell-ms 400 | Out-Null
        Start-Sleep -Seconds 1
        $task = Agent show WEB-5
        if ($task.status -ne 'doing') { throw "WEB-5 is '$($task.status)' after the drag" }
        Shot 'board-after-drag'
    }

    Step 'agent changes show in the app' {
        $added = Agent add WEB 'Added by an agent' --status todo --top
        Wait "card-$($added.id)" 5000
    }

    Step 'the formatting toolbar changes the Markdown and leaves the caret in the text' {
        $item = Agent add WEB 'Toolbar check' --status todo --top --notes 'Toolbar line'
        Wait "card-$($item.id)" 5000
        Invoke-Ui "card-$($item.id)"
        Wait 'notes-toolbar'
        Wait 'panel-how-to-test-toolbar'
        # Giving a field the focus and taking it away writes nothing.
        Ui focus 'notes-input' | Out-Null
        Start-Sleep -Milliseconds 500
        Shot 'notes-editing'
        Ui focus 'panel-title' | Out-Null
        Start-Sleep -Seconds 3
        if ((Agent show $item.id).notes -cne 'Toolbar line') { throw 'Focusing the notes changed them' }

        Invoke-Ui 'panel-expand'
        Wait 'sheet-description-toolbar'
        Wait 'sheet-how-to-test-toolbar'
        Ui focus 'sheet-description-input' | Out-Null
        Ui send-keys 'ctrl+end' --target 'sheet-description-input' --via send-input | Out-Null
        # Real clicks: a button formats the caret's line or word, and the focus stays in the text.
        Click 'sheet-description-format-heading-2'
        Click 'sheet-description-format-bold'
        Start-Sleep -Milliseconds 300
        $focused = Ui get-focused
        if ($focused -notmatch 'sheet-description-input|Description') { throw "expected the description to keep the focus after a toolbar click, got: $focused" }
        Ui send-keys ' done' --verbatim --via send-input | Out-Null
        Ui wait-for 'sheet-description-input' --value 'done' --contains --timeout 10000 | Out-Null
        Shot 'editor-toolbar' -Screen
        Invoke-Ui 'Save'
        Gone 'task-sheet'
        # The typed word is in the bold run, or after it if the box puts it past the hidden marker.
        $notes = (Agent show $item.id).notes
        if ($notes -cnotmatch '^## Toolbar \*\*line( done\*\*|\*\* done)$') { throw "The toolbar did not format the text as expected: $notes" }
        Invoke-Ui 'panel-close'
        Gone 'task-panel'
        Agent delete $item.id --yes | Out-Null
        Gone "card-$($item.id)" 5000
    }

    Step 'list layout' {
        Invoke-Ui 'view-list'
        Wait 'list-layout'
        Wait 'row-WEB-4'
        Shot 'list'
        # A chip changes its value in place, and the store has it.
        Invoke-Ui 'chip-priority-WEB-5'
        Invoke-Ui 'High' --type MenuItem
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-5).priority -ne 'high') { throw "the priority chip left WEB-5 at $((Agent show WEB-5).priority)" }
        Invoke-Ui 'chip-priority-WEB-5'
        Invoke-Ui 'Medium' --type MenuItem
        Invoke-Ui 'chip-status-WEB-6'
        Invoke-Ui 'In Progress' --type MenuItem
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-6).lane -ne 'In Progress') { throw "the status chip left WEB-6 in $((Agent show WEB-6).lane)" }
        Invoke-Ui 'chip-status-WEB-6'
        Invoke-Ui 'To Do' --type MenuItem
        # Every group folds from its band.
        Invoke-Ui 'list-collapse-To Do'
        Wait 'list-lane-collapsed-To Do'
        Gone 'row-WEB-4'
        Invoke-Ui 'list-lane-collapsed-To Do'
        Wait 'row-WEB-4'
        # New work item under a group: Return adds it to that lane.
        Invoke-Ui 'list-new-To Do'
        Wait 'list-new-field-To Do'
        Set-UiValue 'list-new-field-To Do' 'Added from the list'
        Keys 'enter'
        $added = @(@(Agent tasks WEB --status 'To Do') | Where-Object { $_.title -eq 'Added from the list' })
        if ($added.Count -ne 1) { throw "expected 1 work item added from the list, found $($added.Count)" }
        Keys 'esc'
        Gone 'list-new-field-To Do'
        Shot 'list-after-edits'
        Invoke-Ui 'view-kanban'
        Wait 'board'
        # Each view has a shortcut too, in the switcher's order.
        Keys 'ctrl+shift+1'
        Wait 'list-layout'
        Keys 'ctrl+shift+2'
        Wait 'board'
    }

    Step 'gantt layout' {
        Invoke-Ui 'view-gantt'
        Wait 'gantt-timeline'
        # Seeded work in progress has a bar; an item gets one when an agent gives it dates.
        Wait 'gantt-row-WEB-7'
        $start = (Get-Date).AddDays(2).ToString('yyyy-MM-dd')
        $due = (Get-Date).AddDays(9).ToString('yyyy-MM-dd')
        $dated = Agent add WEB 'Dated by an agent' --start $start --due $due
        if ($dated.start -ne $start) { throw "start is $($dated.start)" }
        Wait "gantt-row-$($dated.id)" 5000
        Wait 'gantt-unscheduled'
        Wait 'gantt-count'
        $duration = Ui get-property "gantt-duration-$($dated.id)" --property Name
        if ($duration -notmatch '8 days') { throw "expected a duration of 8 days, got: $duration" }
        # An open item past its due date has a red bar that says so; the one due in 9 days does not.
        $lateStart = (Get-Date).AddDays(-6).ToString('yyyy-MM-dd')
        $lateDue = (Get-Date).AddDays(-1).ToString('yyyy-MM-dd')
        $late = Agent add WEB 'Late on the timeline' --start $lateStart --due $lateDue
        Wait "gantt-bar-$($late.id)" 5000
        $lateName = Ui get-property "gantt-bar-$($late.id)" --property Name
        if ($lateName -notmatch 'overdue') { throw "expected the late bar to say overdue, got: $lateName" }
        $datedName = Ui get-property "gantt-bar-$($dated.id)" --property Name
        if ($datedName -match 'overdue') { throw "a bar due in 9 days says overdue: $datedName" }
        Shot 'gantt'
        Agent archive $late.id | Out-Null
        Gone "gantt-bar-$($late.id)"
        # The three scales draw the same rows; the choice is kept per project.
        Invoke-Ui 'gantt-scale-month'
        Wait "gantt-bar-$($dated.id)"
        Shot 'gantt-month'
        Invoke-Ui 'gantt-scale-quarter'
        Wait "gantt-bar-$($dated.id)"
        Shot 'gantt-quarter'
        Invoke-Ui 'gantt-scale-week'
        Invoke-Ui 'gantt-today'
        Wait "gantt-row-$($dated.id)"
        Invoke-Ui 'view-kanban'
        Wait 'board'
    }

    Step 'calendar layout' {
        Invoke-Ui 'view-calendar'
        Wait 'calendar-grid'
        Wait 'calendar-today-mark'
        $month = (Get-Date).ToString('MMMM yyyy')
        $title = Ui get-property 'calendar-title' --property Name
        if ($title -notmatch [regex]::Escape($month)) { throw "expected the calendar to open on $month, got: $title" }
        # An item is on its due date; one with a start date is a bar from there (two days of this month).
        $first = Get-Date -Day 1
        $due = $first.AddDays(14).ToString('yyyy-MM-dd')
        $from = $first.AddDays(9).ToString('yyyy-MM-dd')
        $single = Agent add WEB 'Due mid month' --due $due
        $bar = Agent add WEB 'A bar on the calendar' --start $from --due $due
        Wait "calendar-item-$($single.id)" 5000
        Wait "calendar-item-$($bar.id)" 5000
        Wait "calendar-day-$due"
        # Items without a due date are listed under the grid.
        Wait 'calendar-no-date'
        # Every row has its week number (ISO: the week its Thursday is in), and the weekend is always there.
        $firstWeekday = [int][cultureinfo]::CurrentCulture.DateTimeFormat.FirstDayOfWeek
        $rowStart = (Get-Date).Date.AddDays(-((([int](Get-Date).DayOfWeek) - $firstWeekday + 7) % 7))
        $thursday = $rowStart.AddDays((4 - [int]$rowStart.DayOfWeek + 7) % 7)
        $weekNumber = [cultureinfo]::InvariantCulture.Calendar.GetWeekOfYear($thursday, 'FirstFourDayWeek', 'Monday')
        $weekName = Ui get-property "calendar-week-$($rowStart.ToString('yyyy-MM-dd'))" --property Name
        if ($weekName -notmatch "Week $weekNumber\b") { throw "expected this week's row to read Week $weekNumber, got: $weekName" }
        foreach ($offset in 0..6) {
            $day = $rowStart.AddDays($offset)
            if ($day.DayOfWeek -in 'Saturday', 'Sunday') { Wait "calendar-day-$($day.ToString('yyyy-MM-dd'))" }
        }
        Shot 'calendar'
        # A click opens the item in the task panel.
        Click "calendar-item-$($single.id)"
        Wait 'task-panel'
        Ui wait-for 'panel-id' --value $single.id --timeout 10000 | Out-Null
        Invoke-Ui 'panel-close'
        # + on a day adds a work item due that day.
        Invoke-Ui "calendar-add-$due"
        Wait 'calendar-add-field'
        Set-UiValue 'calendar-add-field' 'Added from the calendar'
        Keys 'enter'
        $added = @(@(Agent tasks WEB) | Where-Object { $_.title -eq 'Added from the calendar' })
        if ($added.Count -ne 1) { throw "expected 1 work item added from the calendar, found $($added.Count)" }
        if ($added[0].due -ne $due) { throw "expected it due $due, got $($added[0].due)" }
        Wait "calendar-item-$($added[0].id)" 5000
        # The arrows change the month; Today comes back.
        Invoke-Ui 'calendar-next'
        Gone 'calendar-today-mark'
        $next = Ui get-property 'calendar-title' --property Name
        if ($next -notmatch [regex]::Escape((Get-Date -Day 1).AddMonths(1).ToString('MMMM yyyy'))) { throw "expected next month, got: $next" }
        Invoke-Ui 'calendar-previous'
        Invoke-Ui 'calendar-previous'
        Gone 'calendar-today-mark'
        Invoke-Ui 'calendar-today'
        Wait 'calendar-today-mark'
        # Options: the week layout shows one week, and the choice is kept for the project.
        Invoke-Ui 'calendar-options'
        Invoke-Ui 'calendar-layout-week'
        Wait 'calendar-today-mark'
        Gone "calendar-day-$((Get-Date).AddDays(14).ToString('yyyy-MM-dd'))"
        Shot 'calendar-week'
        Invoke-Ui 'calendar-options'
        Invoke-Ui 'calendar-layout-month'
        Wait "calendar-day-$due"
        # A filter hides items here too.
        Agent edit $single.id --priority urgent | Out-Null
        Agent edit $bar.id --priority low | Out-Null
        Invoke-Ui 'filters-button'
        Wait 'filters-panel'
        Invoke-Ui 'filter-priority-urgent'
        Keys 'esc'
        Wait "calendar-item-$($single.id)"
        Gone "calendar-item-$($bar.id)"
        Invoke-Ui 'filters-clear-all'
        Wait "calendar-item-$($bar.id)"
        # Its shortcut, in the switcher's order: List, Kanban, Calendar, Gantt.
        Invoke-Ui 'view-kanban'
        Wait 'board'
        Keys 'ctrl+shift+3'
        Wait 'calendar-grid'
        Invoke-Ui 'view-kanban'
        Wait 'board'
    }

    Step 'spreadsheet layout' {
        Invoke-Ui 'view-spreadsheet'
        Wait 'sheet'
        Wait 'sheet-open-WEB-4'
        Wait 'sheet-header-status'
        Wait 'sheet-header-commit'
        Shot 'spreadsheet'
        # A cell is the List's chip: it changes the value in place, and the store has it.
        Invoke-Ui 'chip-priority-WEB-5'
        Invoke-Ui 'Urgent' --type MenuItem
        Start-Sleep -Milliseconds 500
        if ((Agent show WEB-5).priority -ne 'urgent') { throw "the priority cell left WEB-5 at $((Agent show WEB-5).priority)" }
        Invoke-Ui 'chip-priority-WEB-5'
        Invoke-Ui 'Medium' --type MenuItem
        # A click on a header sorts up, then down, then goes back to board order.
        foreach ($state in 'sorted ascending', 'sorted descending', 'not sorted') {
            Invoke-Ui 'sheet-header-priority'
            Start-Sleep -Milliseconds 500
            $header = Ui get-property 'sheet-header-priority' --property Name
            if ($header -notmatch $state) { throw "expected the Priority header $state, got: $header" }
        }
        # The arrow in a header opens its menu: sort either way, and Hide column (which also ends a sort by it).
        Invoke-Ui 'sheet-menu-due'
        Invoke-Ui 'sheet-sort-down-due'
        Start-Sleep -Milliseconds 500
        $header = Ui get-property 'sheet-header-due' --property Name
        if ($header -notmatch 'sorted descending') { throw "expected the Due date header sorted descending from its menu, got: $header" }
        Invoke-Ui 'sheet-menu-due'
        Invoke-Ui 'sheet-sort-up-due'
        Start-Sleep -Milliseconds 500
        $header = Ui get-property 'sheet-header-due' --property Name
        if ($header -notmatch 'sorted ascending') { throw "expected the Due date header sorted ascending from its menu, got: $header" }
        Invoke-Ui 'sheet-menu-due'
        Invoke-Ui 'sheet-hide-due'
        Gone 'sheet-header-due'
        Invoke-Ui 'sheet-columns'
        Invoke-Ui 'sheet-column-due'
        Wait 'sheet-header-due'
        $header = Ui get-property 'sheet-header-due' --property Name
        if ($header -notmatch 'not sorted') { throw "expected board order after hiding the sorted column, got: $header" }
        # The Columns button hides a column and shows it again.
        Invoke-Ui 'sheet-columns'
        Invoke-Ui 'sheet-column-commit'
        Gone 'sheet-header-commit'
        Invoke-Ui 'sheet-columns'
        Invoke-Ui 'sheet-column-commit'
        Wait 'sheet-header-commit'
        # F2 edits the title in place; Return saves it.
        $title = (Agent show WEB-5).title
        Ui focus 'sheet-open-WEB-5' | Out-Null
        Keys 'f2'
        Wait 'sheet-rename'
        Set-UiValue 'sheet-rename' 'Renamed in the sheet'
        Keys 'enter'
        Gone 'sheet-rename'
        if ((Agent show WEB-5).title -ne 'Renamed in the sheet') { throw "the title cell left WEB-5 as $((Agent show WEB-5).title)" }
        Agent edit WEB-5 --title $title | Out-Null
        # New work item under the rows is the quick add.
        Invoke-Ui 'sheet-new'
        Wait 'list-new-field-To Do'
        Set-UiValue 'list-new-field-To Do' 'Added from the sheet'
        Keys 'enter'
        $added = @(@(Agent tasks WEB --status 'To Do') | Where-Object { $_.title -eq 'Added from the sheet' })
        if ($added.Count -ne 1) { throw "expected 1 work item added from the sheet, found $($added.Count)" }
        Keys 'esc'
        Gone 'list-new-field-To Do'
        Wait "sheet-open-$($added[0].id)" 5000
        Shot 'spreadsheet-after-edits'
        # Its shortcut, in the switcher's order: List, Kanban, Calendar, Spreadsheet, Gantt.
        Invoke-Ui 'view-kanban'
        Wait 'board'
        Keys 'ctrl+shift+4'
        Wait 'sheet'
        Keys 'ctrl+shift+5'
        Wait 'gantt-timeline'
        Invoke-Ui 'view-kanban'
        Wait 'board'
    }

    Step 'analytics' {
        # What a number of the panel reads, from its name: "Total: 18. Show in Work Items".
        function Read-Number([string] $id) {
            $name = Ui get-property "analytics-number-$id" --property Name
            if ("$name" -notmatch ':\s*(\d+)\.') { throw "can't read the number $id from: $name" }
            [int] $Matches[1]
        }
        # The header button opens it; Esc closes it.
        Invoke-Ui 'analytics-button'
        Wait 'analytics-number-total'
        Wait 'analytics-number-total'
        Shot 'analytics' -Screen
        # The six numbers are the store's: every item that isn't archived, by status.
        $all = @(Agent tasks WEB --all)
        $today = (Get-Date).ToString('yyyy-MM-dd')
        $expected = [ordered]@{
            total = $all.Count
            backlog = @($all | Where-Object { $_.status -eq 'backlog' }).Count
            todo = @($all | Where-Object { $_.status -eq 'todo' }).Count
            doing = @($all | Where-Object { $_.status -eq 'doing' }).Count
            done = @($all | Where-Object { $_.status -eq 'done' }).Count
            overdue = @($all | Where-Object { $_.status -ne 'done' -and $_.due -and $_.due -lt $today }).Count
        }
        foreach ($id in $expected.Keys) {
            $shown = Read-Number $id
            if ($shown -ne $expected[$id]) { throw "Analytics shows $shown for $id, the store has $($expected[$id])" }
        }
        # Created vs Done: a point per week with its numbers, by month from the menu, and the table one click away.
        Wait 'analytics-chart'
        Wait 'analytics-legend-lines'
        $week = Ui get-property 'analytics-span' --property Name
        if ("$week" -notmatch 'Weekly') { throw "expected the chart by week first, got: $week" }
        Invoke-Ui 'analytics-span'
        Invoke-Ui 'analytics-span-month'
        Start-Sleep -Milliseconds 400
        $thisMonth = (Get-Date).ToString('yyyy-MM-01')
        Wait "analytics-point-created-$thisMonth"
        $point = Ui get-property "analytics-point-created-$thisMonth" --property Name
        if ("$point" -notmatch "$($expected.total) created") { throw "this month's point doesn't say $($expected.total) created: $point" }
        Invoke-Ui 'analytics-table-toggle'
        Wait 'analytics-table'
        $cell = NameOf "analytics-table-created-$thisMonth"
        if ("$cell" -ne "$($expected.total)") { throw "the table says $cell created this month, the chart $($expected.total)" }
        Wait 'analytics-table-copy'
        Shot 'analytics-table' -Screen
        Invoke-Ui 'analytics-table-toggle'
        # A cell, not 'analytics-table': that also matches the toggle's id, which stays.
        Gone "analytics-table-created-$thisMonth"
        Invoke-Ui 'analytics-span'
        Invoke-Ui 'analytics-span-week'
        # The breakdown by each property; by label it says an item can count twice.
        Wait 'analytics-bars'
        Wait 'analytics-bar-Urgent'
        foreach ($by in 'type', 'label', 'module', 'lane') {
            Invoke-Ui 'analytics-breakdown'
            Invoke-Ui "analytics-breakdown-$by"
            Start-Sleep -Milliseconds 300
            $name = Ui get-property 'analytics-breakdown' --property Name
            if ("$name" -notmatch $by) { throw "expected the breakdown by $by, got: $name" }
        }
        Wait 'analytics-bar-Backlog'
        Invoke-Ui 'analytics-breakdown'
        Invoke-Ui 'analytics-breakdown-label'
        Wait 'analytics-label-note'
        Shot 'analytics-by-label' -Screen
        Invoke-Ui 'analytics-breakdown'
        Invoke-Ui 'analytics-breakdown-priority'
        # A module's ring and percentage.
        Wait 'analytics-modules'
        Wait 'analytics-module-Launch'
        Keys 'esc'
        Gone 'analytics-number-total'
        # The menu item and the Ctrl K command open the same panel.
        Invoke-Ui 'menu-project'
        Invoke-Ui 'command-analytics'
        Wait 'analytics-number-total'
        Keys 'esc'
        Gone 'analytics-number-total'
        Keys 'ctrl+k'
        Wait 'search-palette'
        Ui focus 'search-field' | Out-Null
        Ui send-keys 'analytics' --target 'search-field' --via send-input | Out-Null
        Start-Sleep -Milliseconds 600
        Invoke-Ui 'search-a-analytics'
        Gone 'search-palette'
        Wait 'analytics-number-total'
        # A number closes the panel and shows its items in Work Items, as a filter the header shows.
        Invoke-Ui 'analytics-number-doing'
        Gone 'analytics-number-total'
        Wait 'filter-chip-status-doing'
        $doing = @(Agent tasks WEB --status doing)
        Wait "card-$($doing[0].id)"
        Shot 'analytics-in-progress-items'
        Invoke-Ui 'filter-chip-remove-status-doing'
        Gone 'filter-row'
        Invoke-Ui 'analytics-button'
        Wait 'analytics-number-total'
        Invoke-Ui 'analytics-number-overdue'
        Gone 'analytics-number-total'
        Wait 'filter-chip-overdue'
        Invoke-Ui 'filters-clear-all'
        Gone 'filter-row'
    }

    Step 'modules and labels' {
        Invoke-Ui 'sidebar-tab-modules'
        Wait 'modules-page'
        Shot 'modules'
        Invoke-Ui 'modules-view-menu'
        Invoke-Ui 'List' --type MenuItem
        Wait 'modules-list'
        Wait 'module-row-Launch'
        Shot 'modules-list'
        Invoke-Ui 'modules-view-menu'
        Invoke-Ui 'Cards' --type MenuItem
        Wait 'module-card-Launch'
        Invoke-Ui 'sidebar-tab-labels'
        Wait 'labels-page'
        Shot 'labels'
    }

    Step 'canvas: the list, one canvas with zoom, an agent''s change, comments, and search' {
        # No canvases yet: the tab says so, and the sidebar counts none.
        Keys 'ctrl+5'
        Wait 'canvas-empty'
        $says = NameOf 'sidebar-tab-canvas'
        if ($says -notmatch 'Canvas, 0$') { throw "Canvas says: $says" }
        # An agent makes one and gives no positions; its card shows within a moment.
        $folder = Split-Path $script:store
        $nodes = Join-Path $folder 'canvas-nodes.json'
        $edges = Join-Path $folder 'canvas-edges.json'
        '[{"id":"cart","type":"shape","text":"Cart"},{"id":"pay","type":"shape","shape":"diamond","text":"Payment"},{"id":"done","type":"shape","shape":"ellipse","text":"Done"},{"id":"users","type":"table","label":"users","rows":[{"cells":["id","uuid"],"key":true},["email","text"]]}]' | Set-Content $nodes -Encoding ascii
        '[{"from":"cart","to":"pay"},{"from":"pay","to":"done","label":"paid"}]' | Set-Content $edges -Encoding ascii
        $made = Agent canvas-add WEB 'Checkout flow' --nodes "@$nodes" --edges "@$edges"
        Wait "canvas-card-$($made.id)" 5000
        $says = NameOf 'sidebar-tab-canvas'
        if ($says -notmatch 'Canvas, 1$') { throw "Canvas says: $says" }
        Shot 'canvas-list'

        Invoke-Ui "canvas-open-$($made.id)"
        Wait 'canvas-view'
        foreach ($id in 'canvas-node-cart', 'canvas-node-pay', 'canvas-node-done', 'canvas-node-users', 'canvas-back', 'canvas-fit') { Wait $id }
        if ((NameOf 'canvas-node-pay') -ne 'Diamond: Payment') { throw "The diamond says: $(NameOf 'canvas-node-pay')" }
        if ((NameOf 'canvas-title') -ne 'Checkout flow') { throw "The breadcrumb says: $(NameOf 'canvas-title')" }
        Shot 'canvas'
        # Zoom: 100 %, in, out twice, and back to the whole canvas.
        Invoke-Ui 'canvas-zoom-level'
        if ((NameOf 'canvas-zoom-text') -ne '100 %') { throw "At 100 % it says: $(NameOf 'canvas-zoom-text')" }
        Invoke-Ui 'canvas-zoom-in'
        if ((NameOf 'canvas-zoom-text') -ne '120 %') { throw "Zoomed in it says: $(NameOf 'canvas-zoom-text')" }
        Invoke-Ui 'canvas-zoom-out'
        Invoke-Ui 'canvas-zoom-out'
        if ((NameOf 'canvas-zoom-text') -ne '83 %') { throw "Zoomed out it says: $(NameOf 'canvas-zoom-text')" }
        Invoke-Ui 'canvas-fit'

        # An agent's change shows in the open canvas without opening it again.
        '[{"id":"pay","text":"Pay by card"}]' | Set-Content $nodes -Encoding ascii
        '[{"id":"mail","type":"shape","text":"Send receipt"}]' | Set-Content $edges -Encoding ascii
        Agent canvas-edit $made.id --update-nodes "@$nodes" --add-nodes "@$edges" | Out-Null
        Wait 'canvas-node-mail' 5000
        if ((NameOf 'canvas-node-pay') -ne 'Diamond: Pay by card') { throw "After the agent's change the diamond says: $(NameOf 'canvas-node-pay')" }
        Shot 'canvas-changed'

        # Comments: one written here on the whole canvas, one from an agent on a node; both are
        # counted on the sidebar's row, and the agent's answer shows without opening anything again.
        Invoke-Ui 'canvas-comments-toggle'
        Wait 'canvas-comments'
        Wait 'canvas-comments-empty'
        Set-UiValue 'canvas-comment-input' 'Ask for the address before the payment'
        Invoke-Ui 'canvas-comment-add'
        Wait 'canvas-comment-1' 5000
        $noted = Agent canvas-comment $made.id 'Is this step needed?' --on pay
        Wait "canvas-comment-$($noted.id)" 5000
        Wait "canvas-comment-marker-$($noted.id)"
        if ((NameOf 'canvas-comments-toggle') -ne 'Comments, 2 open') { throw "The comments button says: $(NameOf 'canvas-comments-toggle')" }
        if ((NameOf 'sidebar-tab-canvas') -ne 'Canvas, 1, 2 open comments') { throw "Canvas says: $(NameOf 'sidebar-tab-canvas')" }
        $open = (Agent canvas-comments $made.id).comments
        if ($open.Count -ne 2 -or $open[0].text -ne 'Ask for the address before the payment' -or $open[1].node.text -ne 'Pay by card') { throw "The agent reads: $($open | ConvertTo-Json -Depth 5)" }
        Shot 'canvas-comments'
        Agent canvas-resolve $made.id 1 --reply 'Added an address step' | Out-Null
        Gone 'canvas-comment-1' 5000
        Invoke-Ui "canvas-comment-resolve-$($noted.id)"
        Wait 'canvas-comments-empty' 5000
        Gone "canvas-comment-marker-$($noted.id)"
        Invoke-Ui 'canvas-comments-resolved'
        Wait 'canvas-comment-reopen-1'
        if ((NameOf 'canvas-comment-1') -notmatch '^Resolved comment by You') { throw "The resolved comment says: $(NameOf 'canvas-comment-1')" }
        Invoke-Ui 'canvas-comment-reopen-1'
        Wait 'canvas-comment-resolve-1' 5000
        Shot 'canvas-comments-resolved'
        Invoke-Ui 'canvas-comments-toggle'
        Gone 'canvas-comments'

        # Ctrl K finds it by the text of a node, from another tab.
        Keys 'ctrl+2'
        Keys 'ctrl+k'
        Wait 'search-palette'
        Ui focus 'search-field' | Out-Null
        Ui send-keys 'send receipt' --target 'search-field' --via send-input | Out-Null
        Wait "search-c-$($made.id)" 5000
        Invoke-Ui "search-c-$($made.id)"
        Gone 'search-palette'
        Wait 'canvas-node-mail'

        # Back to the list; a canvas the agent deletes leaves it.
        Invoke-Ui 'canvas-back'
        Wait "canvas-card-$($made.id)"
        Wait "canvas-card-comments-$($made.id)"
        Agent canvas-delete $made.id --yes | Out-Null
        Gone "canvas-card-$($made.id)" 5000
        Wait 'canvas-empty'
        Keys 'ctrl+2'
    }

    Step 'canvas: made and edited in the app, with Undo, then archived and deleted' {
        Keys 'ctrl+5'
        Wait 'canvas-empty'
        Invoke-Ui 'canvas-new'
        Wait 'canvas-view'
        Wait 'canvas-hint'
        $id = @(Agent canvases WEB)[0].id
        # Add > Box opens its text; what is typed is the box's text in the store.
        Invoke-Ui 'canvas-add'
        Invoke-Ui 'canvas-add-box'
        Wait 'canvas-text-input'
        Set-UiValue 'canvas-text-input' 'Start'
        Ui send-keys 'ctrl+enter' --target 'canvas-text-input' --via send-input | Out-Null
        Gone 'canvas-text-input'
        Gone 'canvas-hint'
        $nodes = @((Agent canvas $id).nodes)
        if ($nodes.Count -ne 1 -or $nodes[0].text -ne 'Start') { throw "After Add > Box the canvas has: $($nodes | ConvertTo-Json -Depth 4)" }
        Invoke-Ui 'canvas-add'
        Invoke-Ui 'canvas-add-diamond'
        Wait 'canvas-text-input'
        Set-UiValue 'canvas-text-input' 'Paid?'
        Ui send-keys 'ctrl+enter' --target 'canvas-text-input' --via send-input | Out-Null
        Gone 'canvas-text-input'
        # The new node is the selected one: Color sets it, Undo and Redo take it back and forth.
        function Paid { @((Agent canvas $id).nodes) | Where-Object { $_.text -eq 'Paid?' } }
        Invoke-Ui 'canvas-color'
        Invoke-Ui 'canvas-color-teal'
        $paid = Paid
        if ($paid.color -ne 'teal' -or $paid.shape -ne 'diamond') { throw "The diamond is: $($paid | ConvertTo-Json -Depth 4)" }
        Invoke-Ui 'canvas-undo'
        if ((Paid).color) { throw "Undo left the color: $((Paid).color)" }
        Invoke-Ui 'canvas-redo'
        if ((Paid).color -ne 'teal') { throw 'Redo did not set the color again' }
        Shot 'canvas-edited'
        # An agent draws an arrow between them; Delete takes the selected node and its arrow, Undo brings both back.
        $folder = Split-Path $script:store
        $edges = Join-Path $folder 'canvas-edges.json'
        "[{`"from`":`"$($nodes[0].id)`",`"to`":`"$($paid.id)`",`"label`":`"then`"}]" | Set-Content $edges -Encoding ascii
        Agent canvas-edit $id --add-edges "@$edges" | Out-Null
        Wait 'canvas-edge-label-e1' 5000
        Invoke-Ui 'canvas-delete'
        $now = Agent canvas $id
        if (@($now.nodes).Count -ne 1 -or @($now.edges).Count -ne 0) { throw "After Delete: $(@($now.nodes).Count) nodes, $(@($now.edges).Count) arrows" }
        Invoke-Ui 'canvas-undo'
        $now = Agent canvas $id
        if (@($now.nodes).Count -ne 2 -or @($now.edges).Count -ne 1 -or $now.edges[0].label -ne 'then') { throw "After Undo: $($now | ConvertTo-Json -Depth 5)" }

        # The list: archive from the card's menu, find it under Archived, delete it for good.
        Invoke-Ui 'canvas-back'
        Wait "canvas-card-$id"
        Invoke-Ui "canvas-menu-$id"
        Invoke-Ui "canvas-archive-$id"
        Wait 'canvas-empty' 5000
        Invoke-Ui 'canvas-archived'
        Wait "canvas-restore-$id"
        Shot 'canvas-archived'
        Invoke-Ui "canvas-delete-$id"
        Invoke-Ui "canvas-delete-yes-$id"
        Wait 'canvas-archived-empty' 5000
        if (@(Agent canvases WEB --archived).Count -ne 0) { throw 'The deleted canvas is still in the store' }
        Invoke-Ui 'canvas-archived'
        Wait 'canvas-empty'
        Keys 'ctrl+2'
    }

    Step 'prototypes: the list, a page running, its widths, and its files' {
        # An agent saves one with the command; the tab's count and the list show it.
        $site = Join-Path $folder 'prototype'
        New-Item -ItemType Directory -Force -Path (Join-Path $site 'css') | Out-Null
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [IO.File]::WriteAllText((Join-Path $site 'index.html'), '<!doctype html><html><head><meta charset="utf-8"><title>Checkout</title><link rel="stylesheet" href="css/site.css"></head><body><h1 id="title">Cart</h1><button id="next">Next</button><img src="https://example.com/outside.png" alt=""><script src="app.js"></script></body></html>', $utf8)
        [IO.File]::WriteAllText((Join-Path $site 'css/site.css'), 'body { font: 16px system-ui; margin: 24px; } button { padding: 8px 16px; }', $utf8)
        [IO.File]::WriteAllText((Join-Path $site 'app.js'), 'const steps = ["Cart", "Address", "Pay"]; let at = 0; document.getElementById("next").onclick = () => { at = (at + 1) % steps.length; document.getElementById("title").textContent = steps[at]; };', $utf8)
        $made = Agent prototype-add WEB 'Checkout flow' --folder $site --description 'Three steps to pay'
        if ($made.id -ne 'WEB-P1') { throw "prototype-add answered $($made | ConvertTo-Json -Compress)" }
        Invoke-Ui 'sidebar-tab-prototypes'
        Wait 'prototypes-page'
        Wait 'prototype-card-1'
        $says = NameOf 'sidebar-tab-prototypes'
        if ($says -notmatch 'Prototypes, 1$') { throw "Prototypes says: $says" }
        $says = NameOf 'prototype-card-1'
        if ($says -notmatch 'WEB-P1 Checkout flow, Draft') { throw "The card says: $says" }
        # The list alone starts no web view: that waits for a prototype to be opened.
        $log = Join-Path $folder 'app.log'
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'PROTOTYPE web view made' -Quiet)) { throw 'The list made a web view' }
        Shot 'prototypes'

        Invoke-Ui 'prototype-card-1'
        Wait 'prototype-viewer'
        Wait 'prototype-web' 30000
        for ($try = 0; $try -lt 150 -and -not (Select-String -Path $log -Pattern 'PROTOTYPE opened' -Quiet); $try++) { Start-Sleep -Milliseconds 200 }
        if (-not (Select-String -Path $log -Pattern 'PROTOTYPE opened' -Quiet)) { throw 'The page did not load' }
        # The page asks for a picture on the network: refused, and the page's toolbar says so.
        Wait 'prototype-notice-text'
        $says = NameOf 'prototype-notice'
        if ($says -notmatch 'refused' -or $says -notmatch 'example\.com') { throw "The notice says: $says" }
        Shot 'prototype-page' -Screen
        foreach ($width in 'mobile', 'tablet', 'desktop') {
            Invoke-Ui "prototype-width-$width"
            Wait "prototype-width-$width"
            if ($width -eq 'mobile') { Shot 'prototype-mobile' -Screen }
        }
        # Code: the files of the version shown, as text.
        Invoke-Ui 'prototype-mode-code'
        Wait 'prototype-code'
        Wait 'prototype-file-css/site.css'
        Invoke-Ui 'prototype-file-app.js'
        Wait 'prototype-code-text'
        $says = NameOf 'prototype-code-text'
        if ($says -ne 'app.js') { throw "The code shown is: $says" }
        Shot 'prototype-code'
        Invoke-Ui 'prototype-mode-page'
        Gone 'prototype-code'

        # An agent saves a new version while the page is open: the old one stays until asked.
        [IO.File]::WriteAllText((Join-Path $site 'app.js'), 'document.getElementById("title").textContent = "Version two";', $utf8)
        $saved = Agent prototype-save WEB-P1 --folder $site --note 'One screen'
        if ($saved.version -ne 2) { throw "prototype-save answered $($saved | ConvertTo-Json -Compress)" }
        Wait 'prototype-notice-newer'
        Invoke-Ui 'prototype-notice-newer'
        Gone 'prototype-notice-newer'
        $says = NameOf 'prototype-version'
        if ($says -notmatch 'Version 2') { throw "The page shows: $says" }
        Invoke-Ui 'prototype-reload'
        Invoke-Ui 'prototype-back'
        Wait 'prototype-card-1'
        # A second open uses the web view that is there.
        Invoke-Ui 'prototype-card-1'
        Wait 'prototype-viewer'
        Start-Sleep -Milliseconds 1500
        if (@(Select-String -Path $log -Pattern 'PROTOTYPE web view made').Count -ne 1) { throw 'The web view was made more than once' }
        Invoke-Ui 'prototype-back'
        Wait 'prototype-card-1'
        # How long the opens took, for the ticket's numbers.
        Select-String -Path $log -Pattern 'PROTOTYPE' | ForEach-Object { Write-Host "INFO $script:theme $($_.Line)" }

        # Ctrl K finds it by name from another page.
        Invoke-Ui 'sidebar-tab-overview'
        Keys 'ctrl+k'
        Wait 'search-palette'
        Ui focus 'search-field' | Out-Null
        Ui send-keys 'checkout' --target 'search-field' --via send-input | Out-Null
        Wait 'search-r-WEB-P1'
        Invoke-Ui 'search-r-WEB-P1'
        Wait 'prototype-viewer'
        Invoke-Ui 'prototype-back'
        Wait 'prototype-card-1'
    }

    Step 'prototypes: comments, state, versions, errors, and a work item' {
        Invoke-Ui 'sidebar-tab-prototypes'
        Wait 'prototype-card-1'
        Invoke-Ui 'prototype-card-1'
        Wait 'prototype-viewer'
        # The picture the page asked the network for did not load: that is an error of the run, and the agent reads it.
        Wait 'prototype-errors'
        $read = Agent prototype WEB-P1
        if ("$($read.errors.messages)" -notmatch 'Could not load') { throw "The agent reads these errors: $($read.errors | ConvertTo-Json -Compress)" }
        Invoke-Ui 'prototype-errors'
        Wait 'prototype-errors-list'
        Shot 'prototype-errors' -Screen
        Keys 'esc'

        # A comment about the whole prototype, written in the list beside the page.
        Invoke-Ui 'prototype-comments'
        Wait 'prototype-comments-pane'
        Wait 'prototype-comments-empty'
        Set-UiValue 'prototype-comment-text' 'The title should say Checkout'
        Invoke-Ui 'prototype-comment-add'
        Wait 'prototype-comment-1'
        $read = Agent prototype WEB-P1
        if (@($read.comments).Count -ne 1 -or $read.comments[0].text -ne 'The title should say Checkout') { throw "The agent reads: $($read.comments | ConvertTo-Json -Compress)" }
        # Comment mode: a click in the page presses nothing and names the element for the next comment.
        Invoke-Ui 'prototype-comment-mode'
        Shot 'prototype-comments' -Screen
        Invoke-Ui 'prototype-comment-mode'
        # The agent answers the comment; the app shows it resolved, with the reply.
        Agent prototype-resolve WEB-P1 1 --reply 'Renamed in version 3' | Out-Null
        Wait 'prototype-comments-resolved'
        Gone 'prototype-comment-resolve-1'
        Invoke-Ui 'prototype-comments-resolved'
        Wait 'prototype-comment-reopen-1'
        $says = NameOf 'prototype-comment-1'
        if ($says -notmatch 'resolved') { throw "The comment says: $says" }
        Invoke-Ui 'prototype-comments'
        Gone 'prototype-comments-pane'

        # Versions: the one before, and back to the newest.
        Invoke-Ui 'prototype-version'
        Invoke-Ui 'prototype-version-1'
        Wait 'prototype-notice-newer'
        $says = NameOf 'prototype-version'
        if ($says -ne 'Version 1') { throw "The page shows: $says" }
        Invoke-Ui 'prototype-notice-newer'
        Gone 'prototype-notice-newer'

        # State: an agent may ask for a review; only the app approves.
        try { Agent prototype-edit WEB-P1 --state approved | Out-Null; $refused = $false } catch { $refused = $true }
        if (-not $refused) { throw 'The command approved a prototype' }
        Invoke-Ui 'prototype-state'
        Invoke-Ui 'prototype-state-approved'
        Start-Sleep -Milliseconds 600
        $says = NameOf 'prototype-state'
        if ($says -ne 'State: Approved') { throw "The state says: $says" }
        if ((Agent prototype WEB-P1).state -ne 'approved') { throw 'The store does not say approved' }
        Shot 'prototype-approved'

        # Its work item, from More.
        Invoke-Ui 'prototype-more'
        Invoke-Ui 'prototype-menu-link'
        Wait 'prototype-link-task'
        Shot 'prototype-link' -Screen
        Ui focus 'prototype-link-task' | Out-Null
        Keys 'down'
        Invoke-Ui 'prototype-link-save'
        Wait 'prototype-task'
        if (-not (Agent prototype WEB-P1).task) { throw 'The prototype has no work item in the store' }
        # The work item shows its prototype under Links, and that opens it again.
        Invoke-Ui 'prototype-task'
        Wait 'panel-prototype-1'
        Shot 'panel-prototype'
        Invoke-Ui 'panel-prototype-1'
        Wait 'prototype-viewer'
        Gone 'task-panel'
        Invoke-Ui 'prototype-back'
        Wait 'prototype-card-1'
    }

    Step 'prototypes: tweaks and variants' {
        # Version 3 offers two knobs, and comes in two takes.
        [IO.File]::WriteAllText((Join-Path $site 'tweaks.json'), '[{"name":"Spacing","kind":"number","var":"--space","min":8,"max":48,"step":4,"unit":"px","value":24},{"name":"Dense","kind":"switch","var":"--dense"}]', $utf8)
        [IO.File]::WriteAllText((Join-Path $site 'css/site.css'), 'body { font: 16px system-ui; margin: var(--space, 24px); }', $utf8)
        $saved = Agent prototype-save WEB-P1 --folder $site --note 'With knobs'
        if ($saved.version -ne 3) { throw "prototype-save answered $($saved | ConvertTo-Json -Compress)" }
        [IO.File]::WriteAllText((Join-Path $site 'css/site.css'), 'body { font: 16px Georgia; margin: var(--space, 24px); }', $utf8)
        Agent prototype-save WEB-P1 --folder $site --variant B --note 'In a serif' | Out-Null
        # A new version of an approved prototype is in review again.
        if ((Agent prototype WEB-P1).state -ne 'review') { throw 'A new version left the prototype approved' }
        Invoke-Ui 'prototype-card-1'
        Wait 'prototype-viewer'
        Wait 'prototype-variant-B'
        Wait 'prototype-tweaks'
        Invoke-Ui 'prototype-tweaks'
        Wait 'prototype-tweaks-list'
        Wait 'prototype-tweak-Spacing'
        Shot 'prototype-tweaks' -Screen
        Invoke-Ui 'prototype-tweak-Dense'
        Keys 'esc'
        Gone 'prototype-tweaks-list'
        Start-Sleep -Milliseconds 600
        # Where the knob was left is what the agent reads.
        $read = Agent prototype WEB-P1
        if ($read.tweaks.Dense -ne $true) { throw "The agent reads these tweaks: $($read.tweaks | ConvertTo-Json -Compress)" }
        # The other take, and going on with it.
        Invoke-Ui 'prototype-variant-B'
        Start-Sleep -Milliseconds 800
        $says = NameOf 'prototype-version'
        if ($says -ne 'Version 3 B') { throw "The page shows: $says" }
        Invoke-Ui 'prototype-variant-pick'
        Start-Sleep -Milliseconds 600
        if ((Agent prototype WEB-P1).picked_variant -ne 'B') { throw 'The picked variant is not in the store' }
        Shot 'prototype-variant' -Screen
        Invoke-Ui 'prototype-back'
        Wait 'prototype-card-1'
    }

    Step 'prototypes: the card picture, hand off, a work item from it, and a zip' {
        Invoke-Ui 'prototype-card-1'
        Wait 'prototype-viewer'
        # Opening it takes its picture for the card: one small JPEG in a cache folder.
        $pictures = Join-Path $folder 'PrototypePictures'
        for ($try = 0; $try -lt 50 -and -not (Get-ChildItem $pictures -Filter *.jpg -ErrorAction SilentlyContinue); $try++) { Start-Sleep -Milliseconds 200 }
        $picture = Get-ChildItem $pictures -Filter *.jpg -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $picture) { throw 'Opening the prototype took no picture for its card' }
        if ($picture.Length -gt 30720) { throw "The card's picture is $($picture.Length) bytes" }

        # Hand off: refused until the user approves, then the brief for building it.
        try { Agent prototype-handoff WEB-P1 | Out-Null; $refused = $false } catch { $refused = $true }
        if (-not $refused) { throw 'A prototype in review was handed off' }
        Invoke-Ui 'prototype-state'
        Invoke-Ui 'prototype-state-approved'
        Start-Sleep -Milliseconds 600
        $brief = Agent prototype-handoff WEB-P1
        if ($brief.version -ne 3 -or $brief.variant -ne 'B' -or $brief.tweaks.Dense -ne $true -or @($brief.files).Count -lt 3) {
            throw "The hand-off answered $($brief | ConvertTo-Json -Compress -Depth 4)"
        }
        Invoke-Ui 'prototype-more'
        Shot 'prototype-more' -Screen
        Invoke-Ui 'prototype-menu-handoff'
        Wait 'prototype-handoff'

        # Save as zip (the test's file picker answers), with the version's files in it.
        Invoke-Ui 'prototype-more'
        Invoke-Ui 'prototype-menu-zip'
        $zip = [IO.Path]::ChangeExtension($env:APP_PICK_FILE, '.zip')
        for ($try = 0; $try -lt 50 -and -not (Test-Path $zip); $try++) { Start-Sleep -Milliseconds 200 }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try { $names = @($archive.Entries | ForEach-Object FullName) } finally { $archive.Dispose() }
        if ($names -notcontains 'index.html' -or $names -notcontains 'tweaks.json') { throw "The zip holds: $($names -join ', ')" }

        # New work item from this: the sheet opens about the prototype.
        Invoke-Ui 'prototype-more'
        Invoke-Ui 'prototype-menu-task'
        Wait 'task-sheet'
        Shot 'prototype-work-item' -Screen
        Keys 'ctrl+enter'
        Gone 'task-sheet'
        if (-not (@(Agent tasks WEB) | Where-Object title -eq 'Checkout flow')) { throw 'No work item was made from the prototype' }
        Invoke-Ui 'prototype-back'
        Wait 'prototype-card-1'
        Shot 'prototypes-with-picture'
    }

    Step 'search palette' {
        Keys 'ctrl+k'
        Wait 'search-palette'
        Ui focus 'search-field' | Out-Null
        Ui send-keys 'launch' --target 'search-field' --via send-input | Out-Null
        Start-Sleep -Milliseconds 600
        Shot 'search'
        Ui focus 'search-field' | Out-Null
        Ui send-keys 'esc' --target 'search-field' --via send-input | Out-Null
        Gone 'search-palette'
        Invoke-Ui 'titlebar-search'
        Wait 'search-field'
        # The palette covers the project title on a short window, so the click would land on the palette.
        Click 'spacebar-project-WEB'
        Gone 'search-palette'
    }

    Step 'theme editor' {
        Keys 'ctrl+shift+t'
        Wait 'theme-intensity'
        Wait 'theme-grain'
        Invoke-Ui 'theme-add'
        Wait 'theme-remove'
        Shot 'theme-editor'
        Keys 'esc'
        Gone 'theme-intensity'
    }

    Step 'icon picker' {
        Keys 'ctrl+alt+i'
        Invoke-Ui 'icon-tab-emoji'
        Wait 'icon-search'
        Shot 'icon-picker' -Screen
        Invoke-Ui 'icon-tab-image'
        Add-Type -AssemblyName System.Drawing
        $bitmap = New-Object Drawing.Bitmap(32, 16)
        try { $bitmap.Save($env:APP_PICK_FILE, [Drawing.Imaging.ImageFormat]::Png) }
        finally { $bitmap.Dispose() }
        Invoke-Ui 'icon-choose-image'
        Start-Sleep -Seconds 1
        $project = Agent projects | ForEach-Object { $_ } | Where-Object key -eq 'WEB'
        if (!$project.icon.StartsWith('data:image/png;base64,')) { throw 'PNG project icon was not saved' }
        Keys 'esc'
        Gone 'icon-search'
    }

    Step 'project settings' {
        Invoke-Ui 'menu-project'
        Invoke-Ui 'command-project-settings'
        Wait 'project-settings-name'
        Shot 'project-settings' -Screen
        Keys 'esc'
        Gone 'project-settings-name'
    }

    Step 'manage projects' {
        Invoke-Ui 'menu-project'
        Invoke-Ui 'command-manage-projects'
        Wait 'manage-projects'
        Shot 'manage-projects' -Screen
        Invoke-Ui 'Done' --type Button
        Gone 'manage-projects'
    }

    Step 'project list' {
        Keys 'ctrl+p'
        Wait 'project-list-filter'
        Shot 'project-list' -Screen
        Keys 'esc'
        Gone 'project-list-filter'
    }

    Step 'mark done, archive, and restore from the menus' {
        Keys 'ctrl+2'
        Wait 'board'
        Invoke-Ui 'card-WEB-6'
        Wait 'task-panel'
        Invoke-Ui 'menu-task'
        Invoke-Ui 'command-mark-done'
        Start-Sleep -Seconds 1
        if ((Agent show WEB-6).status -ne 'done') { throw 'WEB-6 is not done' }
        Invoke-Ui 'card-WEB-6'
        Wait 'task-panel'
        Invoke-Ui 'menu-task'
        Invoke-Ui 'command-archive-task'
        Gone 'card-WEB-6'
        $archived = Agent tasks WEB --archived
        if (-not (@($archived) | Where-Object { $_.id -eq 'WEB-6' })) { throw 'WEB-6 is not archived' }
        Invoke-Ui 'menu-project'
        Invoke-Ui 'command-archived-items'
        Wait 'archived-items'
        Shot 'archived-items' -Screen
        Invoke-Ui 'archived-restore-WEB-6'
        Keys 'esc'
        Gone 'archived-items'
        Wait 'card-WEB-6'
    }

    Step 'rename a lane' {
        Invoke-Ui 'lane-menu-Review'
        Invoke-Ui 'lane-rename'
        Wait 'rename-lane-name'
        Set-UiValue 'rename-lane-name' 'QA'
        Shot 'rename-lane' -Screen
        Keys 'enter'
        Wait 'lane-QA'
        $lanes = (& $command --store $script:store tasks WEB --status QA 2>&1)
        if ($LASTEXITCODE -ne 0) { throw "QA lane not in the store: $lanes" }
    }

    Step 'filter by priority' {
        $countBefore = NameOf 'work-item-count'
        Invoke-Ui 'filters-button'
        Start-Sleep -Milliseconds 400
        Shot 'filter-menu' -Screen
        Invoke-Ui 'filter-priority-urgent'
        Gone 'card-WEB-5'
        Wait 'card-WEB-4'
        Invoke-Ui 'filter-priority-low'
        Wait 'card-WEB-4'
        Wait 'card-WEB-6'
        Keys 'esc'
        # One chip per filter in use, and the count follows the filters.
        Wait 'filter-chip-priority-urgent'
        Wait 'filter-chip-priority-low'
        $countFiltered = NameOf 'work-item-count'
        if ("$countFiltered" -eq "$countBefore") { throw "the count chip stayed at $countBefore with a filter on" }
        Shot 'board-filtered'
        Invoke-Ui 'filter-chip-remove-priority-low'
        Gone 'filter-chip-priority-low'
        Gone 'card-WEB-6'
        Wait 'filter-chip-priority-urgent'
        Invoke-Ui 'filters-clear-all'
        Gone 'filter-row'
        Wait 'card-WEB-5'
        $countAfter = NameOf 'work-item-count'
        if ("$countAfter" -ne "$countBefore") { throw "the count chip shows $countAfter after Clear all, expected $countBefore" }
    }

    Step 'new module' {
        Invoke-Ui 'menu-project'
        Invoke-Ui 'command-new-module'
        Wait 'module-editor'
        Set-UiValue 'module-name' 'Accessibility'
        Shot 'module-editor' -Screen
        Keys 'enter'
        Gone 'module-editor'
        Invoke-Ui 'sidebar-tab-modules'
        Wait 'module-card-Accessibility'
    }

    Step 'notes render Markdown with a working checklist' {
        Keys 'ctrl+2'
        Invoke-Ui 'card-WEB-7'
        Wait 'panel-notes'
        Shot 'notes-markdown'
        Invoke-Ui 'panel-close'
    }

    Step 'export and import a file' {
        $file = $env:APP_PICK_FILE
        Invoke-Ui 'menu-file'
        Invoke-Ui 'command-export'
        Start-Sleep -Seconds 2
        if (-not (Test-Path $file)) { throw 'export wrote no file' }
        $json = Get-Content $file -Raw | ConvertFrom-Json
        if (-not $json.version) { throw 'export has no version' }
        Invoke-Ui 'menu-file'
        Invoke-Ui 'command-import'
        Wait 'import-question'
        Shot 'import-question' -Screen
        Invoke-Ui 'Merge' --type Button
        Wait 'import-complete'
        Shot 'import-complete' -Screen
        Invoke-Ui 'OK' --type Button
        Gone 'import-complete'
    }

    Step 'who made and finished a work item' {
        # The command's actor is the agent's name; the app shows its mark on the card, and its
        # name in the panel ("Claude" for a provider it knows, the name itself for one it doesn't).
        Keys 'ctrl+2'
        try {
            $env:OPENBOARD_ACTOR = 'claude'
            $made = Agent add WEB 'Made by an agent' --top
            Wait "agents-$($made.id)"
            Invoke-Ui "card-$($made.id)"
            Ui wait-for 'panel-created-by' --value 'Claude' --timeout 10000 | Out-Null
            $env:OPENBOARD_ACTOR = 'my-bot'
            Agent done $made.id | Out-Null
            $shown = Agent show $made.id
            if ($shown.created_by -ne 'claude' -or $shown.completed_by -ne 'my-bot') { throw "show says created_by '$($shown.created_by)', completed_by '$($shown.completed_by)'" }
            $listed = @(Agent tasks WEB --completed-by my-bot)
            if ($listed.Count -ne 1 -or $listed[0].id -ne $made.id) { throw "tasks --completed-by listed $($listed.Count) items" }
            Ui wait-for 'panel-finished-by' --value 'my-bot' --timeout 10000 | Out-Null
            Shot 'task-panel-agents'
            Invoke-Ui 'panel-tab-history'
            Wait 'history-actor'
            Shot 'task-history-agents'
            Invoke-Ui 'panel-tab-details'
            Invoke-Ui 'panel-close'
        } finally {
            Remove-Item Env:OPENBOARD_ACTOR -ErrorAction SilentlyContinue
            # Leave the board as the next steps expect it.
            if ($made) { Agent delete $made.id --yes | Out-Null }
        }
    }

    Step 'new project' {
        Keys 'ctrl+shift+n'
        Wait 'new-project-name'
        Set-UiValue 'new-project-name' 'Garden'
        Shot 'new-project'
        Invoke-Ui 'new-project-create'
        Wait 'spacebar-project-GAR'
        $projects = Agent projects
        if (-not (@($projects) | Where-Object { $_.key -eq 'GAR' })) { throw 'GAR is not in the store' }
        Shot 'new-project-created'
    }

    Step 'keyboard shortcuts cheat sheet' {
        Invoke-Ui 'menu-help'
        Invoke-Ui 'command-shortcuts'
        Wait 'shortcuts-dialog'
        Shot 'shortcuts-dialog' -Screen
        Keys 'esc'
        Gone 'shortcuts-dialog'
    }

    Step 'check for updates' {
        function Publish([string] $tag) {
            $files = "https://github.com/satyasootar/openboard/releases/download/$tag"
            @{ tag_name = $tag; html_url = 'https://github.com/satyasootar/openboard/releases'; assets = @(
                @{ name = 'OpenBoard-windows-x64.zip'; browser_download_url = "$files/OpenBoard-windows-x64.zip" },
                @{ name = 'OpenBoard-windows-arm64.zip'; browser_download_url = "$files/OpenBoard-windows-arm64.zip" }) } |
                ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $env:APP_UPDATE_FEED -Encoding utf8
        }
        # The answer is a toast in the corner of the window, never a dialog: nothing is dimmed, and the
        # page behind it still takes clicks.
        function Check { Invoke-Ui 'menu-help'; Invoke-Ui 'command-check-updates' }
        Publish 'v99.0.0'
        Check
        Wait 'update-available'
        Ui wait-for 'OpenBoard 99.0.0 is available' --type Text --timeout 10000 | Out-Null
        Wait 'update-install'
        Ui wait-for 'Install and Restart' --type Button --timeout 10000 | Out-Null
        Wait 'update-later'
        Wait 'update-hide'
        Wait 'toast-close'
        Shot 'update-toast' -Screen
        # A dialog over the window: the update toast waits, and comes back when it closes.
        Keys 'ctrl+k'
        Wait 'search-palette'
        Gone 'update-available'
        Keys 'esc'
        Gone 'search-palette'
        Wait 'update-available'
        Invoke-Ui 'update-later'
        Gone 'update-available'
        # Asked for again from Help, it shows again; its x is Later too.
        Check
        Wait 'update-available'
        Invoke-Ui 'toast-close'
        Gone 'update-available'
        # Don't show again hides what the app finds by itself until the next launch; Help still answers.
        Check
        Wait 'update-available'
        Invoke-Ui 'update-hide'
        Gone 'update-available'
        Check
        Wait 'update-available'
        Invoke-Ui 'update-later'
        Gone 'update-available'
        # Not newer than any build: CI builds are 0.0.0. The toast says so and goes by itself (5 s).
        Publish 'v0.0.0'
        Check
        Wait 'update-current'
        Ui wait-for 'OpenBoard is up to date' --type Text --timeout 10000 | Out-Null
        Shot 'update-current' -Screen
        Gone 'update-current' 15000
        # No answer to read: the reason, in a toast.
        Remove-Item -LiteralPath $env:APP_UPDATE_FEED
        Check
        Wait 'update-check-failed'
        Invoke-Ui 'toast-close'
        Gone 'update-check-failed'
        Publish 'v0.0.0'
    }

    Step 'settings window' {
        Invoke-Ui 'menu-file'
        Invoke-Ui 'command-settings'
        $script:main = $script:appId
        $script:appId = 'OpenBoard Settings'
        try {
            Wait 'settings-window' 15000
            if ($script:otherDisplay) { Move-OffPrimary ([OpenBoardTests.Window]::FindWindow([NullString]::Value, 'OpenBoard Settings')) 900 700 }
            foreach ($tab in 'general', 'appearance', 'sidebar', 'board', 'data', 'icon') {
                Invoke-Ui "settings-tab-$tab"
                Start-Sleep -Milliseconds 500
                Shot "settings-$tab"
            }
            Set-UiValue 'settings-search' 'backup'
            Wait 'settings-result-automaticBackups'
            Shot 'settings-search'
            Invoke-Ui 'settings-result-automaticBackups'
            Wait 'setting-backups'
            Set-UiValue 'settings-search' 'update'
            Wait 'settings-result-checkForUpdates'
            Invoke-Ui 'settings-result-checkForUpdates'
            Wait 'setting-check-updates'
            Invoke-Ui 'settings-tab-general'
        } finally {
            $script:appId = $script:main
        }
    }

    Stop-Process -Id $script:appId -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
}

if ($script:failures.Count -gt 0) {
    Write-Host "`n$($script:failures.Count) step(s) failed:`n  $($script:failures -join "`n  ")"
    exit 1
}
Write-Host "`nAll UI steps passed."
