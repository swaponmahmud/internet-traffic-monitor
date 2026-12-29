#define ShellKey "Software\Classes\SystemFileAssociations\" + ArchiveType + "\shell\" + ProgId
Root: HKA; Subkey: "{#ShellKey}.Open"; ValueType: string; ValueData: "Open with {#ProductName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "{#ShellKey}.Open"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Assets\{#ArchiveFileIcon}"",0"
Root: HKA; Subkey: "{#ShellKey}.Open"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKA; Subkey: "{#ShellKey}.Open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""
Root: HKA; Subkey: "{#ShellKey}.ExtractFiles"; ValueType: string; ValueData: "Extract files with CloudCore…"; Flags: uninsdeletekey
Root: HKA; Subkey: "{#ShellKey}.ExtractFiles"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Assets\{#ArchiveFileIcon}"",0"
Root: HKA; Subkey: "{#ShellKey}.ExtractFiles"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKA; Subkey: "{#ShellKey}.ExtractFiles\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" --extract ""%1"""
Root: HKA; Subkey: "{#ShellKey}.ExtractHere"; ValueType: string; ValueData: "Extract Here with CloudCore"; Flags: uninsdeletekey
Root: HKA; Subkey: "{#ShellKey}.ExtractHere"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Assets\{#ArchiveFileIcon}"",0"
Root: HKA; Subkey: "{#ShellKey}.ExtractHere"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKA; Subkey: "{#ShellKey}.ExtractHere\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" --extract-here ""%1"""
Root: HKA; Subkey: "{#ShellKey}.ExtractToFolder"; ValueType: string; ValueData: "Extract to archive folder with CloudCore"; Flags: uninsdeletekey
Root: HKA; Subkey: "{#ShellKey}.ExtractToFolder"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Assets\{#ArchiveFileIcon}"",0"
Root: HKA; Subkey: "{#ShellKey}.ExtractToFolder"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKA; Subkey: "{#ShellKey}.ExtractToFolder\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" --extract-to-folder ""%1"""
#undef ShellKey
