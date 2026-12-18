use serde_json::{Value, json};
use std::{
    fs,
    io::{Read, Write},
    net::{TcpListener, TcpStream},
    path::PathBuf,
    process::{Child, Command},
    sync::atomic::{AtomicU64, Ordering},
    thread::sleep,
    time::{Duration, Instant},
};

pub struct Server {
    pub root: PathBuf,
    pub directory: u16,
    pub ordinary: u16,
    pub island: u16,
    pub gm: u16,
    child: Option<Child>,
}

impl Server {
    pub fn start() -> Self {
        Self::start_with_logging(None)
    }

    pub fn start_with_logging(logging: Option<Value>) -> Self {
        static NEXT: AtomicU64 = AtomicU64::new(1);
        let root = std::env::temp_dir().join(format!(
            "host-{}-{}",
            std::process::id(),
            NEXT.fetch_add(1, Ordering::Relaxed)
        ));
        fs::create_dir(&root).unwrap();
        let reservations = [(); 4].map(|_| TcpListener::bind(("127.0.0.1", 0)).unwrap());
        let [directory, ordinary, island, gm] = reservations
            .each_ref()
            .map(|listener| listener.local_addr().unwrap().port());
        let mut server = Self {
            root,
            directory,
            ordinary,
            island,
            gm,
            child: None,
        };
        let mut config = json!({"directory":directory,"ordinary":ordinary,"island":island,"gm":gm,"database":"test.sqlite","run_directory":"."});
        if let Some(logging) = logging {
            config["logging"] = logging;
        }
        fs::write(
            server.root.join("server.json"),
            serde_json::to_vec(&config).unwrap(),
        )
        .unwrap();
        drop(reservations);
        server.launch();
        server
    }

    pub fn command(&self, action: &str) -> Command {
        let mut command = Command::new(env!("CARGO_BIN_EXE_s9a5"));
        command
            .current_dir(&self.root)
            .arg(action)
            .arg("server.json")
            .env_remove("DNF_LAB_KEY")
            .env_remove("DNF_RESOURCE_CACHE")
            .env("DNF_RESOURCE_PROFILE", "full");
        command
    }

    pub fn launch(&mut self) {
        assert!(self.child.is_none());
        self.child = Some(self.command("serve").spawn().unwrap());
        let child = self.child.as_mut().unwrap();
        let deadline = Instant::now() + Duration::from_secs(20);
        while !self.root.join("ready.json").is_file() {
            assert!(
                child.try_wait().unwrap().is_none(),
                "server exited before ready"
            );
            assert!(Instant::now() < deadline, "ready timeout");
            sleep(Duration::from_millis(20));
        }
        assert_eq!(self.receipt()["pid"], self.child.as_ref().unwrap().id());
    }

    pub fn receipt(&self) -> Value {
        serde_json::from_slice(&fs::read(self.root.join("ready.json")).unwrap()).unwrap()
    }

    pub fn stop(&mut self) {
        assert!(self.command("stop").status().unwrap().success());
        let deadline = Instant::now() + Duration::from_secs(10);
        let child = self.child.as_mut().unwrap();
        loop {
            if let Some(status) = child.try_wait().unwrap() {
                assert!(status.success());
                break;
            }
            assert!(Instant::now() < deadline, "stop timeout");
            sleep(Duration::from_millis(15));
        }
        self.child = None;
        assert!(!self.root.join("ready.json").exists());
    }

    pub fn http(&self, path: &str, body: Option<(&str, &str)>, status: u16) -> String {
        let mut socket = connect(self.gm);
        let method = if body.is_some() { "POST" } else { "GET" };
        let (mime, data) = body.unwrap_or_default();
        write!(socket, "{method} {path} HTTP/1.1\r\nHost: localhost\r\nOrigin: http://localhost:{}\r\nContent-Type: {mime}\r\nContent-Length: {}\r\n\r\n{data}",self.gm,data.len()).unwrap();
        let mut response = String::new();
        socket.read_to_string(&mut response).unwrap();
        assert!(
            response.starts_with(&format!("HTTP/1.1 {status} ")),
            "{response}"
        );
        let (headers, body) = response.split_once("\r\n\r\n").unwrap();
        assert!(headers.contains(&format!("Content-Length: {}", body.len())));
        if path == "/" || path == "/settings" || path.starts_with("/manage/") {
            assert!(headers.contains("Content-Type: text/html; charset=utf-8"));
        }
        body.into()
    }

    pub fn get(&self, path: &str) -> Value {
        serde_json::from_str(&self.http(path, None, 200)).unwrap()
    }
}

impl Drop for Server {
    fn drop(&mut self) {
        if let Some(child) = &mut self.child {
            let _ = child.kill();
            let _ = child.wait();
        }
        // The test owns a newly created, flat directory under the test environment.
        if let Ok(files) = fs::read_dir(&self.root) {
            for file in files.flatten() {
                let _ = fs::remove_file(file.path());
            }
        }
        let _ = fs::remove_dir(&self.root);
    }
}

pub fn connect(port: u16) -> TcpStream {
    let socket = TcpStream::connect(("127.0.0.1", port)).unwrap();
    socket
        .set_read_timeout(Some(Duration::from_secs(5)))
        .unwrap();
    socket
}

pub struct Channel {
    pub socket: TcpStream,
    seq: u16,
}

impl Channel {
    pub fn open(port: u16) -> Self {
        let mut channel = Self {
            socket: connect(port),
            seq: 0,
        };
        channel.receive(1);
        channel
    }

    pub fn receive(&mut self, id: u16) -> Vec<u8> {
        let (received, body) = self.receive_frame();
        assert_eq!(received, id);
        body
    }

    pub fn receive_frame(&mut self) -> (u16, Vec<u8>) {
        let mut header = [0; 16];
        self.socket.read_exact(&mut header).unwrap();
        let id = wire::u16at(&header, 1).unwrap();
        let len = wire::u32at(&header, 3).unwrap() as usize;
        assert!((16..=1 << 20).contains(&len));
        let mut body = vec![0; len - 16];
        self.socket.read_exact(&mut body).unwrap();
        assert_eq!(wire::crc(&body), wire::u32at(&header, 11).unwrap());
        (id, body)
    }

    pub fn request(&mut self, op: u16, data: &[u8]) {
        self.seq += 1;
        self.send_frame(1, op, self.seq, data);
    }

    pub fn send_frame(&mut self, kind: u8, op: u16, sequence: u16, data: &[u8]) {
        let mut frame = vec![kind];
        frame.extend(op.to_le_bytes());
        frame.extend((13 + data.len() as u32).to_le_bytes());
        frame.extend([0; 4]);
        frame.extend(sequence.to_le_bytes());
        frame.extend(data);
        let checksum = wire::crc(&frame[11..]);
        frame[7..11].copy_from_slice(&checksum.to_le_bytes());
        self.socket.write_all(&frame).unwrap();
    }

    pub fn login(&mut self) {
        self.request(1, b"\x05\0\0\x0010001");
        for op in [108, 1, 845, 1959] {
            self.receive(op);
        }
    }

    pub fn creation_body(name: &str) -> Vec<u8> {
        let mut request = vec![16];
        request.extend((name.len() as u32).to_le_bytes());
        request.extend(name.as_bytes());
        request.extend([1, 1, 0, 0, 255, 0, 0, 0, 0]);
        request
    }

    pub fn create(&mut self, name: &str) {
        self.request(5, &Self::creation_body(name));
        assert_eq!(self.receive(5)[0], 1);
        self.receive(2);
    }
}
