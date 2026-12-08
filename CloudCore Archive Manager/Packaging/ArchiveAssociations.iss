#dim ArchiveExtensions[22] {".7z", ".zip", ".rar", ".iso", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".xz", ".txz", ".cab", ".wim", ".arj", ".lzh", ".lzma", ".cpio", ".rpm", ".deb", ".z", ".zst", ".dmg"}
#define ArchiveIndex 0
#sub RegisterArchive
  #define protected ArchiveType ArchiveExtensions[ArchiveIndex]
  #define FormatName UpperCase(Copy(ArchiveType, 2, Len(ArchiveType)))
  #define FormatProgId ProgId + ArchiveType
Root: HKCU; Subkey: "{#CapabilitiesKey}\FileAssociations"; ValueType: string; ValueName: "{#ArchiveType}"; ValueData: "{#FormatProgId}"
Root: HKCU; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: "{#ArchiveType}"
Root: HKCU; Subkey: "Software\Classes\{#ArchiveType}\OpenWithProgids"; ValueType: string; ValueName: "{#FormatProgId}"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\{#FormatProgId}"; ValueType: string; ValueData: "{#FormatName} archive"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\{#FormatProgId}\DefaultIcon"; ValueType: string; ValueData: """{app}\{#AppExe}"",0"
Root: HKCU; Subkey: "Software\Classes\{#FormatProgId}\shell\open"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKCU; Subkey: "Software\Classes\{#FormatProgId}\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""
  #include "ArchiveVerbs.iss"
  #undef FormatProgId
  #undef FormatName
  #undef protected ArchiveType
#endsub
#for {ArchiveIndex = 0; ArchiveIndex < DimOf(ArchiveExtensions); ArchiveIndex++} RegisterArchive
