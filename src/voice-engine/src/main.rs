//! Orpheus's voice engine. Orpheus.exe starts this when you use the voice, and closes it after a few idle minutes so the
//! models' memory is given back. It has no network code of its own to run: Orpheus downloads the models, this only reads them.
//!
//! One JSON object per line. In:
//!   {"cmd":"say","id":1,"text":"...","voice":"C:/.../x.safetensors","speed":0.0}   (speed = Phonon's duration_delta)
//!   {"cmd":"hush"}                                  stop speaking and forget what was queued
//!   {"cmd":"hear","id":2,"pcm":"<base64 16 kHz mono s16le>"}
//!   {"cmd":"warm","what":"say"|"hear"}              load a model ahead of time
//! Out: {"id":1,"rate":24000,"pcm":"<base64 s16le>"} ... {"id":1,"done":true}, {"id":2,"text":"..."}, {"warm":"say"},
//!      and {"id":n,"error":"..."} for either.
//! Arguments: the Phonon folder and the Parakeet folder. It ends when stdin closes.

use std::collections::HashMap;
use std::io::{BufRead, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::mpsc::{Receiver, channel};
use std::sync::{Arc, Mutex};

use base64::Engine as _;
use base64::engine::general_purpose::STANDARD as B64;
use ptts::checkpoint::{Checkpoint, ResolveOptions};
use ptts::preprocess::Lang;
use ptts::synth::{DeviceKind, Quant, SpeechOptions, Synth};
use serde_json::{Value, json};
use transcribe_rs::onnx::Quantization;
use transcribe_rs::onnx::parakeet::{ParakeetModel, ParakeetParams};

type Out = Arc<Mutex<std::io::Stdout>>;
type Any = Box<dyn std::error::Error + Send + Sync>;

const THREADS: usize = 4;

fn send(out: &Out, v: Value) {
    let mut o = out.lock().unwrap_or_else(|e| e.into_inner());
    let _ = writeln!(o, "{v}");
    let _ = o.flush();
}

struct Speaker {
    folder: PathBuf,
    synth: Option<Synth>,
    voices: HashMap<String, String>,
    speed: f64,
}

impl Speaker {
    fn load(&mut self) -> Result<&mut Synth, Any> {
        if self.synth.is_none() {
            let src = self.folder.to_string_lossy().into_owned();
            let cp = Checkpoint::locate(&src, ResolveOptions { quant: Quant::Q80, weights: None })?;
            self.synth = Some(cp.builder(Lang::En).device(DeviceKind::Cpu).build()?);
        }
        Ok(self.synth.as_mut().expect("just loaded"))
    }

    fn say(&mut self, m: &Value, out: &Out, still: impl Fn() -> bool) -> Result<(), Any> {
        let id = &m["id"];
        let text = m["text"].as_str().unwrap_or("").trim();
        let voice = m["voice"].as_str().unwrap_or("").to_string();
        let speed = m["speed"].as_f64().unwrap_or(0.0).clamp(-0.6, 0.6);
        self.load()?;
        if !self.voices.contains_key(&voice) {
            let name = format!("v{}", self.voices.len());
            self.load()?.add_voice_file(&name, Path::new(&voice))?;
            self.voices.insert(voice.clone(), name);
        }
        if speed != self.speed {
            self.load()?.set_conditions(HashMap::from([("duration_delta".into(), speed.to_string())]))?;
            self.speed = speed;
        }
        let name = self.voices[&voice].clone();
        let synth = self.load()?;
        if !text.is_empty() {
            let stream = synth.stream_with(text, &SpeechOptions::default().voice(name))?;
            let rate = stream.sample_rate();
            for chunk in stream {
                if !still() {
                    break; // dropping the stream stops its workers
                }
                let pcm: Vec<u8> = chunk?.iter().flat_map(|x| ((x.clamp(-1.0, 1.0) * 32767.0) as i16).to_le_bytes()).collect();
                send(out, json!({"id": id, "rate": rate, "pcm": B64.encode(pcm)}));
            }
        }
        Ok(())
    }
}

fn speak(rx: Receiver<(u64, Value)>, folder: PathBuf, out: Out, turn: Arc<AtomicU64>) {
    let mut s = Speaker { folder, synth: None, voices: HashMap::new(), speed: 0.0 };
    for (t, m) in rx {
        if m["cmd"] == "warm" {
            send(&out, match s.load() { Ok(_) => json!({"warm": "say"}), Err(e) => json!({"warm": "say", "error": e.to_string()}) });
            continue;
        }
        let still = || turn.load(Ordering::Relaxed) == t;
        if still() {
            if let Err(e) = s.say(&m, &out, still) {
                send(&out, json!({"id": m["id"], "error": e.to_string()}));
                continue;
            }
        }
        send(&out, json!({"id": m["id"], "done": true}));
    }
}

fn listen(rx: Receiver<Value>, folder: PathBuf, out: Out) {
    let mut model: Option<ParakeetModel> = None;
    for m in rx {
        let mut run = || -> Result<Value, Any> {
            if model.is_none() {
                model = Some(ParakeetModel::load(&folder, &Quantization::Int8)?);
            }
            if m["cmd"] == "warm" {
                return Ok(json!({"warm": "hear"}));
            }
            let raw = B64.decode(m["pcm"].as_str().unwrap_or(""))?;
            let pcm: Vec<f32> = raw.chunks_exact(2).map(|b| i16::from_le_bytes([b[0], b[1]]) as f32 / 32768.0).collect();
            let text = if pcm.len() < 1600 {
                String::new()
            } else {
                model.as_mut().expect("loaded").transcribe_with(&pcm, &ParakeetParams::default())?.text
            };
            Ok(json!({"id": m["id"], "text": text.trim()}))
        };
        let reply = run().unwrap_or_else(|e| json!({"id": m["id"], "warm": if m["cmd"] == "warm" { json!("hear") } else { Value::Null }, "error": e.to_string()}));
        send(&out, reply);
    }
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    if args.len() < 3 {
        eprintln!("usage: orpheus-voice <phonon folder> <parakeet folder>");
        std::process::exit(2);
    }
    xn::set_num_threads(THREADS);
    let out: Out = Arc::new(Mutex::new(std::io::stdout()));
    let turn = Arc::new(AtomicU64::new(0));
    let (say, say_rx) = channel();
    let (hear, hear_rx) = channel();
    let (o1, o2, t1) = (out.clone(), out.clone(), turn.clone());
    let (f1, f2) = (PathBuf::from(&args[1]), PathBuf::from(&args[2]));
    std::thread::spawn(move || speak(say_rx, f1, o1, t1));
    std::thread::spawn(move || listen(hear_rx, f2, o2));
    for line in std::io::stdin().lock().lines() {
        let Ok(line) = line else { break };
        let Ok(m) = serde_json::from_str::<Value>(&line) else { continue };
        match (m["cmd"].as_str(), m["what"].as_str()) {
            (Some("say"), _) | (Some("warm"), Some("say")) => {
                let _ = say.send((turn.load(Ordering::Relaxed), m));
            }
            (Some("hush"), _) => {
                turn.fetch_add(1, Ordering::Relaxed);
            }
            (Some("hear"), _) | (Some("warm"), Some("hear")) => {
                let _ = hear.send(m);
            }
            _ => {}
        }
    }
    std::process::exit(0); // Orpheus has gone, or doesn't need the voice now
}
