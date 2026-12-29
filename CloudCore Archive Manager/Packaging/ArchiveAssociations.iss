#dim ArchiveExtensions[22] {".7z", ".zip", ".rar", ".iso", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".xz", ".txz", ".cab", ".wim", ".arj", ".lzh", ".lzma", ".cpio", ".rpm", ".deb", ".z", ".zst", ".dmg"}
#define ArchiveIndex 0
#sub RegisterArchive
  #define protected ArchiveType ArchiveExtensions[ArchiveIndex]
  #define FormatName UpperCase(Copy(ArchiveType, 2, Len(ArchiveType)))
  #define FormatProgId ProgId + ArchiveType
Root: HKA; Subkey: "{#CapabilitiesKey}\FileAssociations"; ValueType: string; ValueName: "{#ArchiveType}"; ValueData: "{#FormatProgId}"
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: "{#ArchiveType}"
Root: HKA; Subkey: "Software\Classes\{#ArchiveType}\OpenWithProgids"; ValueType: string; ValueName: "{#FormatProgId}"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\{#FormatProgId}"; ValueType: string; ValueData: "{#FormatName} archive"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\{#FormatProgId}\DefaultIcon"; ValueType: string; ValueData: """{app}\Assets\{#ArchiveFileIcon}"",0"
Root: HKA; Subkey: "Software\Classes\{#FormatProgId}\shell\open"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKA; Subkey: "Software\Classes\{#FormatProgId}\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""
  #include "ArchiveVerbs.iss"
  #undef FormatProgId
  #undef FormatName
  #undef protected ArchiveType
#endsub
#for {ArchiveIndex = 0; ArchiveIndex < DimOf(ArchiveExtensions); ArchiveIndex++} RegisterArchive
