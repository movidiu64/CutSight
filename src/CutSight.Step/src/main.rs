//! Reads a STEP file with solidcore and writes its triangles as a binary STL, in millimetres.
//!
//! `cutsight-step part.step part.stl`: on success one line of JSON about the bodies and what was left out;
//! otherwise the reason on the error output, and exit code 1.
//!
//! With `part.igs` in the place of the STL it writes the same solids as IGES, for the export of the viewer.

use std::io::{BufWriter, Write};

use kernel::{ExportBody, IssueKind, MeshTolerance, StepHeader, StepImport};
use serde_json::json;

/// solidcore asks for deep stacks (its README, "WebAssembly stack size").
const STACK: usize = 64 << 20;

/// More triangles than this are of no use to the viewer: the part is divided coarser.
const MANY_TRIANGLES: usize = 3_000_000;

type Triangle = [[f32; 3]; 3];

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let [from, to] = args.as_slice() else {
        eprintln!("usage: cutsight-step part.step part.stl|part.igs");
        std::process::exit(2);
    };
    let _ = rayon::ThreadPoolBuilder::new().stack_size(STACK).build_global();
    let (from, to) = (from.clone(), to.clone());
    let done = std::thread::Builder::new().stack_size(STACK).spawn(move || convert(&from, &to)).map(std::thread::JoinHandle::join);
    match done {
        Ok(Ok(Ok(report))) => println!("{report}"),
        Ok(Ok(Err(reason))) => fail(&reason),
        Ok(Err(_)) => fail("the reader stopped at an error of its own"),
        Err(e) => fail(&e.to_string()),
    }
}

fn fail(reason: &str) -> ! {
    eprintln!("{reason}");
    std::process::exit(1);
}

fn convert(from: &str, to: &str) -> Result<serde_json::Value, String> {
    let bytes = std::fs::read(from).map_err(|e| e.to_string())?;
    // Names may be in the letters of an older Windows; the geometry is plain ASCII.
    let import = kernel::step_import_unchecked(&String::from_utf8_lossy(&bytes)).map_err(|e| e.to_string())?;
    if std::path::Path::new(to).extension().is_some_and(|e| e.eq_ignore_ascii_case("igs")) {
        return iges(&import, to, time_of(&String::from_utf8_lossy(&bytes)));
    }
    let mut chord = chord(&import);
    let mut bodies = mesh(&import, chord);
    while bodies.iter().map(|b| b.triangles.len()).sum::<usize>() > MANY_TRIANGLES && chord < 1.0 {
        chord *= 4.0;
        bodies = mesh(&import, chord);
    }
    if bodies.iter().all(|b| b.triangles.is_empty()) {
        return Err("no surface of it could be turned into triangles".into());
    }
    write(to, &bodies).map_err(|e| e.to_string())?;
    let parts: Vec<_> = bodies.iter().map(|b| json!({ "name": b.name, "triangles": b.triangles.len(), "closed": b.closed, "missing": b.missing })).collect();
    Ok(json!({ "within": chord, "bodies": parts, "problems": problems(&import) }))
}

/// The solids of the file with their surfaces as they are. `missing` is only known for triangles, and is 0 here.
fn iges(import: &StepImport, to: &str, time_stamp: String) -> Result<serde_json::Value, String> {
    let bodies: Vec<_> = import.bodies.iter().map(|b| ExportBody { name: b.name.clone(), body: &b.body, color: None }).collect();
    if bodies.is_empty() {
        return Err("there is no solid in the file".into());
    }
    let header = StepHeader { file_name: "part.igs".into(), time_stamp, description: "Stock cut by a program, from CutSight".into(), ..StepHeader::default() };
    let text = kernel::iges_export_bodies(&bodies, &header).map_err(|e| e.to_string())?;
    std::fs::write(to, text).map_err(|e| e.to_string())?;
    let parts: Vec<_> = import.bodies.iter().map(|b| json!({ "name": b.name, "triangles": 0, "closed": b.closed, "missing": 0 })).collect();
    Ok(json!({ "within": 0.0, "bodies": parts, "problems": problems(import) }))
}

/// When the STEP file was written, as its header says it.
fn time_of(step: &str) -> String {
    let words = step.split("FILE_NAME(").nth(1).map(|header| header.split('\''));
    words.and_then(|mut w| w.nth(3)).filter(|t| t.len() == 19 && t.contains('T')).unwrap_or_default().to_string()
}

/// How far a triangle may stand off the surface: 0.005 mm on a part of 100 mm.
fn chord(import: &StepImport) -> f64 {
    let size = import.bodies.iter().map(|b| b.body.size()).fold(0.0, f64::max);
    (size / 20_000.0).clamp(0.002, 0.05)
}

struct Body {
    name: String,
    triangles: Vec<Triangle>,
    closed: bool,
    /// Faces without triangles.
    missing: usize,
}

fn mesh(import: &StepImport, chord: f64) -> Vec<Body> {
    // What the file marks as hidden is left out, unless there is nothing else.
    let all_hidden = import.bodies.iter().all(|b| b.hidden);
    let shown = import.bodies.iter().filter(|b| all_hidden || !b.hidden);
    let body = |b: &kernel::ImportedBody| {
        let (triangles, missing) = match b.body.mesh(&MeshTolerance::display(chord)) {
            Ok(m) => {
                let mut with = vec![false; b.body.face_count()];
                for &face in &m.tri_face {
                    if let Some(seen) = with.get_mut(face as usize) {
                        *seen = true;
                    }
                }
                let corner = |i: u32| m.positions.get(i as usize).map(|p| [p.x as f32, p.y as f32, p.z as f32]);
                let triangles = m.triangles.iter().filter_map(|&[a, b, c]| Some([corner(a)?, corner(b)?, corner(c)?])).collect();
                (triangles, with.iter().filter(|seen| !**seen).count())
            }
            Err(_) => (Vec::new(), b.body.face_count()),
        };
        Body { name: b.name.clone(), triangles, closed: b.closed, missing }
    };
    shown.map(body).collect()
}

/// What a person has to know: something of the file is not in the triangles, or its size was guessed. What was only
/// repaired on the way is not told.
fn problems(import: &StepImport) -> Vec<serde_json::Value> {
    let kind = |k: IssueKind| match k {
        IssueKind::NotImported | IssueKind::Refused => Some("left_out"),
        IssueKind::ImportedAsSurfaces | IssueKind::OpenBody => Some("open"),
        IssueKind::FaceLeftOut => Some("face_left_out"),
        IssueKind::UnitAssumed | IssueKind::PositionUnitAssumed => Some("unit"),
        // Faces that are not shown are counted in `mesh`.
        IssueKind::FacesNotShown | IssueKind::NeedsRepair | IssueKind::Repaired | IssueKind::File => None,
    };
    let issues = import.report.issues.iter();
    issues.filter_map(|i| Some(json!({ "kind": kind(i.kind)?, "part": i.part, "faces": i.faces, "detail": i.detail }))).collect()
}

fn write(to: &str, bodies: &[Body]) -> std::io::Result<()> {
    let count: usize = bodies.iter().map(|b| b.triangles.len()).sum();
    let count = u32::try_from(count).map_err(std::io::Error::other)?;
    let mut out = BufWriter::new(std::fs::File::create(to)?);
    out.write_all(&[0; 80])?;
    out.write_all(&count.to_le_bytes())?;
    for corners in bodies.iter().flat_map(|b| &b.triangles) {
        out.write_all(&[0; 12])?; // the normal: readers work it out
        for value in corners.as_flattened() {
            out.write_all(&value.to_le_bytes())?;
        }
        out.write_all(&[0; 2])?;
    }
    out.flush()
}
