# Ghostty shell integration for PowerShell (Windows).
#
# Ghostty starts PowerShell with this script as an inline command
# (`pwsh|powershell -NoExit -EncodedCommand ...`), after the user's profiles
# have loaded, so it wraps the prompt and the PSReadLine Enter binding the
# profile set up. To load it from a profile instead:
#
#   . 'C:\path\to\ghostty\shell-integration\powershell\ghostty.ps1'
#
# What it reports, all written straight to the console so that nothing ends
# up in the pipeline or in a command's output:
#
#   OSC 133;A   prompt starts (on a fresh line)
#   OSC 133;B   prompt ends, input starts
#   OSC 133;C   input ended, a command is about to run
#   OSC 133;D   command finished, with its exit status
#   OSC 7       working directory, when it changes
#
# `GHOSTTY_SHELL_FEATURES` gates the optional parts, like the other shells:
# `cursor` sets a bar cursor at the prompt, `title` sets the window title,
# `path` puts Ghostty's binary directory on PATH.
#
# Everything lives in the global scope: with -EncodedCommand the script
# scope is gone once the script has run, while the prompt it defines runs
# for the rest of the session.
#
# This file is ASCII only: it is passed as UTF-16LE through -EncodedCommand
# and is also meant to be readable in any editor.

if ($global:GhosttyShellIntegration) { return }
$global:GhosttyShellIntegration = $true

$global:ghostty_esc = [char]0x1b
$global:ghostty_bel = [char]0x07
# Surrounded by commas so that a feature can be found with -like.
$global:ghostty_features = ",$($env:GHOSTTY_SHELL_FEATURES),"
$global:ghostty_running = $false
$global:ghostty_exit_before = 0
$global:ghostty_cwd = $null
# The raw standard output, so that the bytes do not go through PowerShell's
# own output encoding (which is the OEM code page on Windows).
$global:ghostty_stdout = [Console]::OpenStandardOutput()
$global:ghostty_utf8 = New-Object System.Text.UTF8Encoding $false

# The prompt the user's profile defined, before we wrap it.
$global:ghostty_prompt = (Get-Command prompt -CommandType Function -ErrorAction SilentlyContinue).ScriptBlock
if ($null -eq $global:ghostty_prompt) { return }

# Add Ghostty's binary directory to PATH if the path feature is enabled.
if ($global:ghostty_features -like '*,path,*' -and $env:GHOSTTY_BIN_DIR) {
    if (";$env:PATH;".IndexOf(";$env:GHOSTTY_BIN_DIR;", [StringComparison]::OrdinalIgnoreCase) -lt 0) {
        $env:PATH = "$env:PATH;$env:GHOSTTY_BIN_DIR"
    }
}

function global:ghostty_write([string]$text) {
    $bytes = $global:ghostty_utf8.GetBytes($text)
    $global:ghostty_stdout.Write($bytes, 0, $bytes.Length)
}

# Whether a feature is enabled. The cursor feature carries a value
# ("cursor:blink", "cursor:steady"), so it matches with a colon too.
function global:ghostty_feature([string]$name) {
    $f = $global:ghostty_features
    return ($f -like "*,${name},*") -or ($f -like "*,${name}:*,*")
}

# OSC 2 window title: the working directory at the prompt, the command line
# while it runs. Control characters are removed so that a title can never
# carry an escape sequence of its own.
function global:ghostty_write_title([string]$text) {
    if (-not (ghostty_feature 'title')) { return }
    if ($text.Length -gt 200) { $text = $text.Substring(0, 200) }
    ghostty_write ($global:ghostty_esc + ']2;' + ($text -replace '[\x00-\x1f]', '') + $global:ghostty_bel)
}

# The working directory as a file URI path ("/C:/Program%20Files"), or $null
# when it is not a local drive path (a UNC path, or a provider other than
# the file system).
function global:ghostty_uri_path {
    $path = $PWD.ProviderPath
    if ($path -notmatch '^[A-Za-z]:\\') { return $null }
    $segments = $path.Substring(3) -split '\\' | ForEach-Object { [Uri]::EscapeDataString($_) }
    return '/' + $path.Substring(0, 2) + '/' + ($segments -join '/')
}

# Whether Enter on this input would run it: a statement that is still
# missing something (an open brace, a quote) continues on the next line
# instead.
function global:ghostty_input_complete([string]$text) {
    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$tokens, [ref]$errors)
    foreach ($e in $errors) { if ($e.IncompleteInput) { return $false } }
    return $true
}

function global:prompt {
    # The first two statements capture the status of the command that just
    # finished; anything else would overwrite $?.
    $ok = $?
    $le = $LASTEXITCODE
    $esc = $global:ghostty_esc
    $bel = $global:ghostty_bel

    if ($global:ghostty_running) {
        # 133;C is only sent when Enter accepted a line, so a command did
        # run. $LASTEXITCODE only means something when a native command
        # changed it: a cmdlet that failed leaves the old value in place.
        $status = if ($ok) { 0 } elseif ($le -ne $global:ghostty_exit_before -and $le -gt 0 -and $le -le 255) { $le } else { 1 }
        ghostty_write ($esc + ']133;D;' + $status + $bel)
        $global:ghostty_running = $false
    }

    # Start of the prompt, on a fresh line, and clicking the prompt moves
    # the cursor within the line.
    ghostty_write ($esc + ']133;A;cl=line' + $bel)

    $cwd = ghostty_uri_path
    if ($null -ne $cwd -and $cwd -ne $global:ghostty_cwd) {
        $global:ghostty_cwd = $cwd
        ghostty_write ($esc + ']7;file://localhost' + $cwd + $bel)
    }
    ghostty_write_title $PWD.Path

    if (ghostty_feature 'cursor') {
        # 5 = blinking bar, 6 = steady bar.
        $shape = if ($global:ghostty_features -like '*,cursor:steady,*') { '6' } else { '5' }
        ghostty_write ($esc + '[' + $shape + ' q')
    }

    # End of the prompt, start of input.
    ghostty_write ($esc + ']133;B' + $bel)

    # Hand $? back to the user's prompt: it is read-only, so a failing
    # statement that prints nothing and records nothing is the only way.
    if (-not $ok) { Write-Error -ErrorAction Ignore 'ghostty' }

    & $global:ghostty_prompt
}

# 133;C needs PSReadLine; without it there is no hook before a command
# runs, so command timing and notifications stay off while the prompt marks
# and the working directory still work.
$global:ghostty_set_handler = Get-Command Set-PSReadLineKeyHandler -ErrorAction SilentlyContinue
if ($global:ghostty_set_handler -and (Get-Module PSReadLine)) {
    # The Enter binding this replaces. The parameter is -Key in PSReadLine
    # 2.0 (Windows PowerShell 5.1) and -Chord in later versions; the objects
    # it returns name the key either way.
    $global:ghostty_enter = Get-PSReadLineKeyHandler -Bound |
        Where-Object {
            ($_.PSObject.Properties['Chord'] -and $_.Chord -eq 'Enter') -or
            ($_.PSObject.Properties['Key'] -and $_.Key -eq 'Enter')
        } |
        Select-Object -First 1

    if ($global:ghostty_enter) {
        $enter_handler = {
            param($key, $arg)

            $line = $null
            $cursor = 0
            [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$line, [ref]$cursor)
            if ($line.Trim().Length -gt 0 -and (ghostty_input_complete $line)) {
                ghostty_write_title $line
                if (ghostty_feature 'cursor') {
                    # Back to the terminal's default shape while the command runs.
                    ghostty_write ($global:ghostty_esc + '[0 q')
                }
                ghostty_write ($global:ghostty_esc + ']133;C' + $global:ghostty_bel)
                $global:ghostty_exit_before = $LASTEXITCODE
                $global:ghostty_running = $true
            }

            # Do what Enter did before.
            $prev = $global:ghostty_enter
            if ($prev.ScriptBlock) {
                & $prev.ScriptBlock $key $arg
            } else {
                [Microsoft.PowerShell.PSConsoleReadLine]::$($prev.Function)()
            }
        }

        if ($global:ghostty_set_handler.Parameters.ContainsKey('Chord')) {
            Set-PSReadLineKeyHandler -Chord Enter -ScriptBlock $enter_handler
        } else {
            Set-PSReadLineKeyHandler -Key Enter -ScriptBlock $enter_handler
        }
    }
}
