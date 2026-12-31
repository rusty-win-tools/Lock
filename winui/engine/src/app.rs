use anyhow::{Context, Result, bail, ensure};
use rusty_lock_engine::{
    restart::Id,
    scan::{self, Progress, Report},
};
use serde::Serialize;
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, HashSet},
    fs,
    os::windows::fs::MetadataExt,
    path::{Component, Path, PathBuf, Prefix},
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    thread::{self, JoinHandle},
};
use windows_sys::Win32::{
    Storage::FileSystem::{
        FILE_ATTRIBUTE_OFFLINE, FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS,
        FILE_ATTRIBUTE_RECALL_ON_OPEN, FILE_ATTRIBUTE_REPARSE_POINT, GetDriveTypeW,
    },
    System::WindowsProgramming::{DRIVE_CDROM, DRIVE_FIXED, DRIVE_RAMDISK, DRIVE_REMOVABLE},
};

struct Job {
    cancelled: Arc<AtomicBool>,
    progress: Arc<Mutex<Progress>>,
    worker: JoinHandle<Report>,
}

#[derive(Default)]
pub struct Engine {
    job: Option<Job>,
}

#[derive(Serialize)]
struct Process<'a> {
    pid: u32,
    started: u64,
    name: &'a str,
    image: Option<&'a str>,
    kind: &'a str,
    services: &'a [String],
    advice: &'a str,
    files: &'a [usize],
}

#[derive(Serialize)]
struct File<'a> {
    path: &'a str,
    users: Vec<usize>,
}

fn snapshot(report: &Report) -> Value {
    let ids: BTreeMap<Id, usize> = report
        .processes
        .keys()
        .enumerate()
        .map(|(i, id)| (*id, i))
        .collect();
    let processes: Vec<_> = report
        .processes
        .iter()
        .map(|(id, usage)| {
            let process = &usage.process;
            Process {
                pid: id.pid,
                started: id.started(),
                name: &process.name,
                image: process.image.as_deref(),
                kind: process.kind,
                services: &process.services,
                advice: process.advice,
                files: &usage.files,
            }
        })
        .collect();
    let files: Vec<_> = report
        .files
        .iter()
        .map(|file| File {
            path: &file.path,
            users: file.users.iter().map(|id| ids[id]).collect(),
        })
        .collect();
    json!({"finished":true, "files":files, "processes":processes,"inUse":report.in_use,
        "issues":report.issues,"issueCount":report.issue_count,"stopped":report.stopped})
}

fn local_path(path: &Path) -> Result<bool> {
    let Some(Component::Prefix(prefix)) = path.components().next() else {
        bail!("Choose an absolute drive path")
    };
    let Prefix::Disk(letter) = prefix.kind() else {
        bail!("Choose a local drive, not a device or share")
    };
    let text = path.to_str().context("Choose a Unicode path")?;
    ensure!(
        path.is_absolute()
            && text.encode_utf16().count() <= 4096
            && !text.chars().any(char::is_control)
            && !text.contains('/')
            && !text[2..].contains(':')
            && !text
                .split('\\')
                .any(|p| p.ends_with(['.', ' ']) || p.contains('\0')),
        "Choose an absolute local file or folder."
    );
    for part in text[3..].split('\\') {
        let stem = part
            .split('.')
            .next()
            .unwrap_or("")
            .trim_end()
            .to_ascii_uppercase();
        let port = ["COM", "LPT"].iter().any(|prefix| {
            stem.strip_prefix(prefix)
                .is_some_and(|n| n.chars().count() == 1 && "0123456789¹²³".contains(n))
        });
        ensure!(
            !matches!(
                stem.as_str(),
                "AUX" | "PRN" | "CON" | "NUL" | "CONIN$" | "CONOUT$"
            ) && !port,
            "Device names cannot be inspected."
        );
    }
    let root = [letter as u16, 58, 92, 0];
    ensure!(
        matches!(
            unsafe { GetDriveTypeW(root.as_ptr()) },
            DRIVE_FIXED | DRIVE_REMOVABLE | DRIVE_RAMDISK | DRIVE_CDROM
        ),
        "Network and unavailable drives cannot be inspected."
    );
    let mut ancestors: Vec<_> = path.ancestors().collect();
    ancestors.reverse();
    for entry in ancestors {
        let meta = fs::symlink_metadata(entry)?;
        ensure!(
            meta.file_attributes()
                & (FILE_ATTRIBUTE_REPARSE_POINT
                    | FILE_ATTRIBUTE_OFFLINE
                    | FILE_ATTRIBUTE_RECALL_ON_OPEN
                    | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS)
                == 0,
            "Skipped a link, junction or offline item"
        );
        if entry == path {
            ensure!(
                meta.is_file() || meta.is_dir(),
                "Choose a regular file or folder."
            );
            return Ok(meta.is_dir());
        }
        ensure!(meta.is_dir(), "A parent path is not a folder.");
    }
    bail!("Choose a file or folder.")
}

fn review(r: &Value) -> Result<Value> {
    let paths: Vec<PathBuf> = serde_json::from_value(r["paths"].clone())?;
    let existing: Vec<PathBuf> = serde_json::from_value(r["existing"].clone())?;
    let limit = if r["handoff"] == true { 64 } else { 10_000 };
    ensure!(
        (1..=limit).contains(&paths.len()) && existing.len() <= 10_000,
        "Choose 1–{limit} local files or folders."
    );
    let mut known: HashSet<_> = existing.into_iter().collect();
    let mut added = Vec::new();
    for path in paths {
        let directory = local_path(&path).with_context(|| path.display().to_string())?;
        if known.insert(path.clone()) {
            ensure!(
                known.len() <= 10_000,
                "Select no more than 10,000 files or folders."
            );
            added.push(json!({"path":path,"folder":directory}));
        }
    }
    Ok(json!(added))
}

fn inspect(roots: Vec<PathBuf>, cancelled: &AtomicBool, progress: &Mutex<Progress>) -> Report {
    let mut issues = Report::default();
    let mut local = vec![];
    for path in roots {
        if cancelled.load(Ordering::Relaxed) {
            issues.stopped = true;
            return issues;
        }
        match local_path(&path) {
            Ok(_) => local.push(path),
            Err(error) => issues.issue(format!("{}: {error:#}", path.display())),
        }
    }
    let mut report = scan::run(&local, |step| {
        *progress.lock().unwrap() = step;
        !cancelled.load(Ordering::Relaxed)
    });
    report.issue_count += issues.issue_count;
    report.issues.extend(issues.issues);
    report.issues.truncate(32);
    report.stopped |= cancelled.load(Ordering::Relaxed);
    report
}

impl Engine {
    pub fn handle(&mut self, r: &Value) -> Result<Value> {
        match r["op"].as_str() {
            Some("checkInputs") => review(r),
            Some("checkFile" | "checkLocation") => {
                let path = Path::new(r["path"].as_str().context("Select a file.")?);
                let folder = local_path(path)?;
                ensure!(
                    !folder || r["op"] == "checkLocation",
                    "The file is no longer available."
                );
                Ok(json!({"folder":folder}))
            }
            Some("scan") => {
                ensure!(self.job.is_none(), "An inspection is already running.");
                let mut roots: Vec<PathBuf> = serde_json::from_value(r["paths"].clone())?;
                ensure!(
                    (1..=10_000).contains(&roots.len()),
                    "Choose 1–10,000 local files or folders."
                );
                let mut seen = HashSet::new();
                roots.retain(|p| seen.insert(p.clone()));
                let cancelled = Arc::new(AtomicBool::new(false));
                let progress = Arc::new(Mutex::new(Progress::Starting));
                let stop = cancelled.clone();
                let update = progress.clone();
                let worker = thread::Builder::new()
                    .name("File inspection".into())
                    .spawn(move || inspect(roots, &stop, &update))?;
                self.job = Some(Job {
                    worker,
                    progress,
                    cancelled,
                });
                Ok(json!(true))
            }
            Some("stop") => {
                if let Some(job) = &self.job {
                    job.cancelled.store(true, Ordering::Relaxed);
                }
                Ok(json!(true))
            }
            Some("poll") => {
                let job = self.job.as_ref().context("No inspection is running.")?;
                if !job.worker.is_finished() {
                    let (status, progress) = match *job.progress.lock().unwrap() {
                        Progress::Starting => ("Starting inspection…".to_owned(), None),
                        Progress::Collecting(count) => {
                            (format!("Finding files · {count} found"), None)
                        }
                        Progress::Checking { done, total } => (
                            format!("Checking {done} of {total} files"),
                            Some(100.0 * done as f64 / total.max(1) as f64),
                        ),
                    };
                    return Ok(json!({"finished":false,"status":status,"percent":progress}));
                }
                let job = self.job.take().context("Missing inspection")?;
                let report = job
                    .worker
                    .join()
                    .map_err(|_| anyhow::anyhow!("Inspection stopped unexpectedly"))?;
                Ok(snapshot(&report))
            }
            _ => bail!("Unknown inspection command"),
        }
    }
}

impl Drop for Engine {
    fn drop(&mut self) {
        if let Some(job) = self.job.take() {
            job.cancelled.store(true, Ordering::Relaxed);
            let _ = job.worker.join();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::os::windows::fs::OpenOptionsExt;

    fn finish(engine: &mut Engine) -> Result<Value> {
        while !engine.job.as_ref().unwrap().worker.is_finished() {
            thread::yield_now();
        }
        engine.handle(&json!({"op":"poll"}))
    }

    #[test]
    fn report_links_only_the_held_file_to_its_owner_then_refreshes() -> Result<()> {
        let dir = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let held = dir.path().join("held.txt");
        fs::write(&held, b"fixture")?;
        fs::write(dir.path().join("other.txt"), b"other")?;
        let lock = fs::OpenOptions::new()
            .read(true)
            .share_mode(0)
            .open(&held)?;
        let mut engine = Engine::default();
        let request = json!({"op":"scan","paths":[dir.path(),held]});
        engine.handle(&request)?;
        assert!(engine.handle(&request).is_err());
        let data = finish(&mut engine)?;
        let owners = data["processes"].as_array().unwrap();
        let (owner, process) = owners
            .iter()
            .enumerate()
            .find(|(_, p)| p["pid"] == std::process::id())
            .context("Missing owner")?;
        assert_eq!(process["files"].as_array().unwrap().len(), 1);
        let index = process["files"][0].as_u64().unwrap() as usize;
        assert_eq!(data["files"][index]["path"], json!(held));
        assert!(
            data["files"][index]["users"]
                .as_array()
                .unwrap()
                .contains(&json!(owner))
        );
        drop(lock);
        engine.handle(&request)?;
        let refreshed = finish(&mut engine)?;
        assert!(
            !refreshed["processes"]
                .as_array()
                .unwrap()
                .iter()
                .any(|p| p["pid"] == std::process::id())
        );
        Ok(())
    }

    #[test]
    fn invalid_inputs_and_cancellation_are_not_reported_as_clean() -> Result<()> {
        let mut engine = Engine::default();
        engine.handle(
            &json!({"op":"scan","paths":[r"\\host\share",r"C:\root\..\child",r"C:\name:stream",r"C:\NUL.txt",r"C:\COM1"]}),
        )?;
        let data = finish(&mut engine)?;
        assert_eq!(data["issueCount"], 5);
        assert_eq!(data["files"], json!([]));
        let report = inspect(
            vec![PathBuf::from("ignored")],
            &AtomicBool::new(true),
            &Mutex::new(Progress::Starting),
        );
        assert_eq!(snapshot(&report)["stopped"], true);
        Ok(())
    }

    #[test]
    fn reviewed_inputs_are_validated_as_a_batch_and_never_start_an_inspection() -> Result<()> {
        let dir = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let path = dir.path().join("one.txt");
        fs::write(&path, b"no content read")?;
        let mut engine = Engine::default();
        let data = engine.handle(&json!({"op":"checkInputs","handoff":true,"existing":[],"paths":[path,dir.path(),path]}))?;
        assert_eq!(
            data,
            json!([{"path":path,"folder":false},{"path":dir.path(),"folder":true}])
        );
        let additions = engine.handle(
            &json!({"op":"checkInputs","existing":[dir.path()],"paths":[dir.path(),path]}),
        )?;
        assert_eq!(additions, json!([{"path":path,"folder":false}]));
        for bad in [
            json!([]),
            json!([path, r"\\server\share"]),
            json!([path, path.join("not a child")]),
            json!(vec![&path; 65]),
        ] {
            assert!(
                engine
                    .handle(&json!({"op":"checkInputs","handoff":true,"existing":[],"paths":bad}))
                    .is_err()
            );
        }
        assert!(engine.job.is_none());
        assert!(
            engine
                .handle(&json!({"op":"checkFile","path":dir.path()}))
                .is_err()
        );
        assert_eq!(
            engine.handle(&json!({"op":"checkLocation","path":dir.path()}))?["folder"],
            true
        );
        Ok(())
    }
}
