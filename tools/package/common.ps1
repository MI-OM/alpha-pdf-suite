# Shared helpers for the packaging scripts (spike S6). Dot-source this file.
# Works in Windows PowerShell 5.1 and PowerShell 7.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$RepoRoot = Split-Path (Split-Path $PSScriptRoot)
$OnWindows = $PSVersionTable.PSEdition -eq 'Desktop' -or $IsWindows

# The package identity used by every format (decisions for review, Q46). Names avoid real domains:
# "test" is a reserved top-level domain (RFC 2606), until the project owns one. The MSIX publisher is
# a test certificate's; the Microsoft Store assigns the real identity when the name is reserved.
$PackageInfo = @{
    DisplayName          = 'fiypdf'
    Description          = 'fiypdf preview: read, mark up and organise PDF documents.'
    Command              = 'fiypdf'
    Engine               = 'fiypdf-engine'
    BundleId             = 'test.fiypdf.preview'
    PackageName          = 'fiypdf.Preview'
    Publisher            = 'CN=fiypdf Preview Test Signing'
    PublisherDisplayName = 'fiypdf'
}

function Invoke-Native {
    # Runs a native command and stops on a non-zero exit code.
    param([Parameter(Mandatory)] [string] $FilePath, [string[]] $Arguments = @())
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$FilePath exited with code $LASTEXITCODE." }
}

function Get-FolderSize {
    param([Parameter(Mandatory)] [string] $Path)
    $files = @(Get-ChildItem $Path -Recurse -File)
    [pscustomobject]@{ Files = $files.Count; Bytes = ($files | Measure-Object Length -Sum).Sum }
}

function Write-Notice {
    # Prints a line, and in GitHub Actions also a public annotation (readable without signing in).
    param([Parameter(Mandatory)] [string] $Title, [Parameter(Mandatory)] [string] $Message)
    if ($env:GITHUB_ACTIONS -eq 'true') { "::notice title=$Title::$Message" } else { "$Title`: $Message" }
}

function Format-Megabytes {
    param([double] $Bytes)
    '{0:N1} MB' -f ($Bytes / 1MB)
}

function Get-ElfVersionNeeds {
    # The symbol versions an ELF file needs from each shared library: its version references
    # (.gnu.version_r), which the dynamic loader checks before the program starts, each with the
    # undefined symbols that need it (.dynsym and .gnu.version). Read directly, so packaging needs
    # no binutils. Returns nothing for a file that is not ELF.
    param([Parameter(Mandatory)] [string] $Path)
    $b = [System.IO.File]::ReadAllBytes($Path)
    if ($b.Length -lt 64 -or $b[0] -ne 0x7F -or $b[1] -ne 0x45 -or $b[2] -ne 0x4C -or $b[3] -ne 0x46) { return }
    if ($b[4] -ne 2 -or $b[5] -ne 1) { throw "$Path is ELF, but not 64-bit little-endian." }

    function U16([long] $At) { [long][BitConverter]::ToUInt16($b, $At) }
    function U32([long] $At) { [long][BitConverter]::ToUInt32($b, $At) }
    function Text([long] $At) { [System.Text.Encoding]::ASCII.GetString($b, $At, [Array]::IndexOf($b, [byte]0, [int]$At) - $At) }

    $sectionTable = [BitConverter]::ToInt64($b, 0x28)
    $sectionSize = U16 0x3A
    $sectionCount = U16 0x3C
    if ($sectionCount -eq 0) { throw "$Path has no section headers, so its version references cannot be read." }
    $sections = for ($i = 0; $i -lt $sectionCount; $i++) {
        $at = $sectionTable + $i * $sectionSize
        [pscustomobject]@{ Type = U32 ($at + 4); Offset = [BitConverter]::ToInt64($b, $at + 24); Size = [BitConverter]::ToInt64($b, $at + 32); Link = U32 ($at + 40); Info = U32 ($at + 44) }
    }
    $verneed = $sections | Where-Object Type -eq 0x6FFFFFFE | Select-Object -First 1   # SHT_GNU_verneed
    if (-not $verneed) { return }
    $dynsym = $sections | Where-Object Type -eq 11 | Select-Object -First 1             # SHT_DYNSYM
    $versym = $sections | Where-Object Type -eq 0x6FFFFFFF | Select-Object -First 1     # SHT_GNU_versym

    # Undefined dynamic symbols, by the version index each needs. Index 0 is local, 1 unversioned.
    $symbolsByIndex = @{}
    if ($dynsym -and $versym) {
        $names = $sections[$dynsym.Link].Offset
        for ($s = 1; $s -lt $dynsym.Size / 24; $s++) {                                  # Elf64_Sym entries
            $symbol = $dynsym.Offset + $s * 24
            if ((U16 ($symbol + 6)) -ne 0) { continue }                                  # defined in this file
            $index = (U16 ($versym.Offset + $s * 2)) -band 0x7FFF
            if ($index -lt 2) { continue }
            if (-not $symbolsByIndex.ContainsKey($index)) { $symbolsByIndex[$index] = New-Object System.Collections.Generic.List[string] }
            $symbolsByIndex[$index].Add((Text ($names + (U32 $symbol))))
        }
    }

    $strings = $sections[$verneed.Link].Offset
    $need = $verneed.Offset
    for ($n = 0; $n -lt $verneed.Info; $n++) {                                          # Elf64_Verneed entries
        $library = Text ($strings + (U32 ($need + 4)))
        $aux = $need + (U32 ($need + 8))
        for ($a = 0; $a -lt (U16 ($need + 2)); $a++) {                                  # Elf64_Vernaux entries
            $index = U16 ($aux + 6)
            $symbols = [string[]]@()
            if ($symbolsByIndex.ContainsKey($index)) { $symbols = $symbolsByIndex[$index].ToArray() }
            [pscustomobject]@{ Library = $library; Version = Text ($strings + (U32 ($aux + 8))); Symbols = $symbols }
            $aux += U32 ($aux + 12)
        }
        $need += U32 ($need + 12)
    }
}

function Get-RuntimeLibraryFloor {
    # The newest glibc, libstdc++ and libgcc symbol versions that the ELF files in a folder need,
    # and which files need them. A system with an older glibc cannot start them (spike results,
    # finding 53).
    param([Parameter(Mandatory)] [string] $Folder)
    $needs = foreach ($file in Get-ChildItem $Folder -File) {
        foreach ($need in Get-ElfVersionNeeds $file.FullName) {
            if ($need.Version -eq 'GLIBC_ABI_DT_RELR') {
                # Packed relative relocations, which glibc supports from 2.36.
                [pscustomobject]@{ Family = 'GLIBC'; Version = [version]'2.36'; File = $file.Name; Symbols = [string[]]@('(packed relocations)') }
            }
            elseif ($need.Version -match '^(GLIBC|GLIBCXX|CXXABI|GCC)_(\d+(\.\d+)+)$') {
                [pscustomobject]@{ Family = $Matches[1]; Version = [version]$Matches[2]; File = $file.Name; Symbols = $need.Symbols }
            }
        }
    }
    foreach ($family in $needs | Group-Object Family | Sort-Object Name) {
        $newest = ($family.Group | Sort-Object Version -Descending | Select-Object -First 1).Version
        $top = @($family.Group | Where-Object { $_.Version -eq $newest })
        [pscustomobject]@{
            Family  = $family.Name
            Version = $newest
            Files   = @($top | ForEach-Object File | Sort-Object -Unique)
            Symbols = @($top | ForEach-Object { $_.Symbols } | Sort-Object -Unique)
        }
    }
}

function Copy-BrandIcon {
    # The fiypdf mark at one size, from assets/brand, where tools/brand/make-icons.ps1 draws it.
    param([Parameter(Mandatory)] [int] $Size, [Parameter(Mandatory)] [string] $Path)
    $source = Join-Path $RepoRoot "assets/brand/fiypdf-$Size.png"
    if (-not (Test-Path $source)) { throw "assets/brand has no $Size-pixel icon. Add the size to tools/brand/make-icons.ps1 and run it." }
    New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null
    Copy-Item $source $Path
}
