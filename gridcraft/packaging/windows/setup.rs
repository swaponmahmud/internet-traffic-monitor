#![windows_subsystem = "windows"]
#![forbid(unsafe_code)]

use std::ffi::OsString;
use std::fs::{self, File, OpenOptions};
use std::io::{self, Read, Write};
use std::os::windows::fs::{MetadataExt, OpenOptionsExt};
use std::path::{Component, Path, PathBuf, Prefix};
use std::process::{self, Command};

const VERSION: &str = env!("GRIDCRAFT_SETUP_VERSION");
const MSI: &[u8] = include_bytes!(env!("GRIDCRAFT_SETUP_MSI"));
const REPARSE_POINT: u32 = 0x400;
const OPEN_REPARSE_POINT: u32 = 0x0020_0000;
const SHARE_READ: u32 = 1;

struct Options {
    action: &'static str,
    flags: Vec<OsString>,
}

fn read_options(args: &[OsString]) -> Result<Options, String> {
    let mut args = args.iter();
    let mut action = None;
    let mut display = None;
    let mut log = None;
    let mut no_restart = false;
    while let Some(argument) = args.next() {
        let flag = argument.to_string_lossy().to_ascii_lowercase();
        match flag.as_str() {
            "/install" | "/uninstall" | "/repair" => {
                let switch = match flag.as_str() {
                    "/uninstall" => "/x",
                    "/repair" => "/fomus",
                    _ => "/i",
                };
                if action.replace(switch).is_some() {
                    return Err("Choose only one of /install, /uninstall, or /repair.".into());
                }
            }
            "/quiet" | "/passive" => {
                if display.replace(flag).is_some() {
                    return Err("Choose only one of /quiet or /passive.".into());
                }
            }
            "/norestart" => no_restart = true,
            "/log" => {
                let path = args.next().filter(|path| !path.is_empty() && !path.to_string_lossy().starts_with(['/', '-']));
                let Some(path) = path else { return Err("Supply a log file path after /log.".into()) };
                let path = std::path::absolute(path).map_err(|error| format!("Cannot resolve the log file path ({error})."))?;
                if log.replace(path).is_some() {
                    return Err("Supply only one /log path.".into());
                }
            }
            _ => return Err(format!("Unknown setup option {argument:?}. Use /install, /uninstall, /repair, /quiet, /passive, /norestart, or /log path.")),
        }
    }

    let mut flags: Vec<OsString> = display.into_iter().map(Into::into).collect();
    if no_restart {
        flags.push("/norestart".into());
    }
    if let Some(path) = log {
        flags.extend([OsString::from("/log"), path.into_os_string()]);
    }
    Ok(Options { action: action.unwrap_or("/i"), flags })
}

fn local_directory(name: &str) -> io::Result<PathBuf> {
    let path = std::env::var_os(name).map(PathBuf::from).unwrap_or_default();
    let local_drive = matches!(path.components().next(), Some(Component::Prefix(prefix)) if matches!(prefix.kind(), Prefix::Disk(_)));
    if local_drive && path.is_absolute() && !path.components().any(|part| matches!(part, Component::ParentDir)) {
        Ok(path)
    } else {
        Err(io::Error::new(io::ErrorKind::InvalidInput, format!("{name} does not name an absolute local directory")))
    }
}

fn check_directory(path: &Path) -> io::Result<()> {
    let info = fs::symlink_metadata(path)?;
    if info.is_dir() && info.file_attributes() & REPARSE_POINT == 0 {
        Ok(())
    } else {
        Err(io::Error::new(io::ErrorKind::InvalidInput, format!("{} is not an ordinary directory", path.display())))
    }
}

fn cache_directory() -> io::Result<PathBuf> {
    if VERSION.split('.').any(|part| part.is_empty() || !part.bytes().all(|ch| ch.is_ascii_digit())) {
        return Err(io::Error::new(io::ErrorKind::InvalidInput, "the embedded setup version is invalid"));
    }
    let mut path = local_directory("LOCALAPPDATA")?;
    for ancestor in path.ancestors() {
        check_directory(ancestor)?;
    }
    for directory in ["CloudCoreSoft", "GridCraft", "InstallerCache", VERSION] {
        path.push(directory);
        match fs::create_dir(&path) {
            Ok(()) => (),
            Err(error) if error.kind() == io::ErrorKind::AlreadyExists => (),
            Err(error) => return Err(error),
        }
        check_directory(&path)?;
    }
    Ok(path)
}

fn verified_package(path: &Path) -> io::Result<File> {
    // Keep this read handle open while msiexec runs so the verified file cannot be overwritten or
    // replaced. Windows Installer can read it through another handle.
    let mut file = OpenOptions::new().read(true).share_mode(SHARE_READ).custom_flags(OPEN_REPARSE_POINT).open(path)?;
    let metadata = file.metadata()?;
    let mismatch = || io::Error::new(io::ErrorKind::InvalidData, format!("{} does not match the MSI embedded in this installer", path.display()));
    if !metadata.is_file() || metadata.file_attributes() & REPARSE_POINT != 0 || metadata.len() != MSI.len() as u64 {
        return Err(mismatch());
    }
    let mut buffer = [0; 64 * 1024];
    for expected in MSI.chunks(buffer.len()) {
        let actual = &mut buffer[..expected.len()];
        file.read_exact(actual)?;
        if actual != expected {
            return Err(mismatch());
        }
    }
    Ok(file)
}

fn temporary_package(directory: &Path) -> io::Result<(File, PathBuf)> {
    for index in 0..64 {
        let path = directory.join(format!(".package-{}-{index}.tmp", process::id()));
        match OpenOptions::new().write(true).create_new(true).share_mode(0).open(&path) {
            Ok(file) => return Ok((file, path)),
            Err(error) if error.kind() == io::ErrorKind::AlreadyExists => (),
            Err(error) => return Err(error),
        }
    }
    Err(io::Error::new(io::ErrorKind::AlreadyExists, "cannot create a temporary MSI in the installer cache"))
}

fn cache_package(directory: &Path, path: &Path) -> io::Result<File> {
    match verified_package(path) {
        Ok(file) => return Ok(file),
        Err(error) if error.kind() == io::ErrorKind::NotFound => (),
        Err(error) => return Err(error),
    }
    let (mut file, temporary) = temporary_package(directory)?;
    let write_result = file.write_all(MSI).and_then(|()| file.sync_all());
    drop(file);
    let result = write_result.and_then(|()| {
        match fs::rename(&temporary, path) {
            Ok(()) => verified_package(path),
            // A simultaneous setup can already have published and opened the same version.
            Err(error) => match verified_package(path) {
                Err(missing) if missing.kind() == io::ErrorKind::NotFound => Err(error),
                winner => winner,
            },
        }
    });
    let _ = fs::remove_file(temporary);
    result
}

fn run_setup(options: Options) -> Result<i32, String> {
    let system32 = local_directory("SystemRoot").map_err(|error| error.to_string())?.join("System32");
    let directory = cache_directory().map_err(|error| format!("Cannot prepare the GridCraft installer cache ({error})."))?;
    let package = directory.join(format!("gridcraft-{VERSION}-windows-x64.msi"));
    let _verified = cache_package(&directory, &package).map_err(|error| format!("Cannot verify the GridCraft installer package ({error})."))?;
    let status = Command::new(system32.join("msiexec.exe"))
        .current_dir(system32)
        .arg(options.action)
        .arg(&package)
        .args(options.flags)
        .status()
        .map_err(|error| format!("Cannot start Windows Installer ({error})."))?;
    status.code().ok_or_else(|| "Windows Installer did not return a status code.".into())
}

fn show_error(message: &str, interactive: bool) {
    eprintln!("GridCraft Setup: {message}");
    if let (true, Ok(windows)) = (interactive, local_directory("SystemRoot")) {
        let system32 = windows.join("System32");
        let powershell = system32.join(r"WindowsPowerShell\v1.0\powershell.exe");
        let _ = Command::new(powershell)
            .current_dir(system32)
            .args(["-NoLogo", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command"])
            .arg("Add-Type -AssemblyName System.Windows.Forms; [void][System.Windows.Forms.MessageBox]::Show($env:GRIDCRAFT_SETUP_ERROR, 'GridCraft (Bangla) Setup', 'OK', 'Error')")
            .env("GRIDCRAFT_SETUP_ERROR", message)
            .status();
    }
}

fn main() {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let interactive = !args.iter().filter_map(|arg| arg.to_str()).any(|arg| ["/quiet", "/passive"].iter().any(|flag| arg.eq_ignore_ascii_case(flag)));
    let options = match read_options(&args) {
        Ok(options) => options,
        Err(message) => {
            show_error(&message, interactive);
            process::exit(1639);
        }
    };
    match run_setup(options) {
        Ok(code) => process::exit(code),
        Err(message) => {
            show_error(&message, interactive);
            process::exit(1603);
        }
    }
}
