// Community search sidebar for Digital Logic Sim (Custom).
// Usage: dls-search.exe <game process id>   Docks itself to the right edge of the game window.
#![windows_subsystem = "windows"]

use std::time::{Duration, Instant};
use tao::{
    dpi::{LogicalPosition, LogicalSize, PhysicalPosition, PhysicalSize},
    event::{Event, StartCause, WindowEvent},
    event_loop::{ControlFlow, EventLoopBuilder},
    platform::windows::{WindowBuilderExtWindows, WindowExtWindows},
    window::WindowBuilder,
};
use windows_sys::Win32::{Foundation::*, UI::WindowsAndMessaging::*};
use wry::{Rect, WebContext, WebViewBuilder};

enum Msg {
    Toolbar(String),
    Open(String),
}

const BAR: f64 = 122.0;

fn search_url(tab: &str, query: &str) -> String {
    let q = query.trim();
    let e = |s: &str| urlencoding::encode(s).into_owned();
    match tab {
        "dls-pictures" => format!("https://duckduckgo.com/?q={}&iax=images&ia=images", e(&format!("sebastian lague digital logic sim {q}"))),
        "dls-videos" => format!("https://www.youtube.com/results?search_query={}", e(&format!("digital logic sim sebastian lague {q}"))),
        "dls-chips" => format!("https://duckduckgo.com/?q={}", e(&format!("\"digital logic sim\" chips {q} (site:github.com OR site:itch.io)"))),
        "dls" if q.is_empty() => "https://sebastian.itch.io/digital-logic-sim/community".into(),
        "dls" => format!("https://duckduckgo.com/?q={}", e(&format!("site:itch.io \"digital logic sim\" {q}"))),
        "cv" if q.is_empty() => "https://circuitverse.org/projects/tags/logic%20gates".into(),
        "cv" => format!("https://duckduckgo.com/?q={}", e(&format!("site:circuitverse.org {q}"))),
        "se" if q.is_empty() => "https://electronics.stackexchange.com/questions/tagged/digital-logic".into(),
        "se" => format!("https://electronics.stackexchange.com/search?q={}", e(q)),
        "reddit" if q.is_empty() => "https://www.reddit.com/r/beneater/".into(),
        "reddit" => format!("https://www.reddit.com/r/beneater/search/?q={}", e(q)),
        _ => {
            let q = if q.is_empty() { "logic gates" } else { q };
            format!("https://duckduckgo.com/?q={}&iax=images&ia=images", e(&format!("{q} logic circuit diagram")))
        }
    }
}

struct Find {
    pid: u32,
    hwnd: HWND,
}

unsafe extern "system" fn enum_cb(hwnd: HWND, l: LPARAM) -> BOOL {
    let f = &mut *(l as *mut Find);
    let mut pid = 0u32;
    GetWindowThreadProcessId(hwnd, &mut pid);
    if pid == f.pid && IsWindowVisible(hwnd) != 0 && GetWindow(hwnd, GW_OWNER).is_null() {
        f.hwnd = hwnd;
        return 0;
    }
    1
}

fn find_window(pid: u32) -> HWND {
    let mut f = Find { pid, hwnd: std::ptr::null_mut() };
    unsafe { EnumWindows(Some(enum_cb), &mut f as *mut _ as LPARAM) };
    f.hwnd
}

fn main() {
    let Some(pid) = std::env::args().nth(1).and_then(|a| a.parse::<u32>().ok()) else { return };

    let event_loop = EventLoopBuilder::<Msg>::with_user_event().build();
    let game = find_window(pid);
    if game.is_null() {
        return;
    }

    let window = WindowBuilder::new()
        .with_title("DLS Search")
        .with_decorations(false)
        .with_skip_taskbar(true)
        .with_always_on_top(true)
        .with_undecorated_shadow(false)
        .build(&event_loop)
        .unwrap();
    let me = window.hwnd() as HWND;

    let data = std::env::var_os("LOCALAPPDATA").map(|p| std::path::PathBuf::from(p).join("DigitalLogicSimSearch"));
    let mut ctx = WebContext::new(data);
    let scale = window.scale_factor();
    let size = window.inner_size().to_logical::<f64>(scale);
    let bar_rect = |w: f64| Rect {
        position: LogicalPosition::new(0.0, 0.0).into(),
        size: LogicalSize::new(w, BAR).into(),
    };
    let page_rect = |w: f64, h: f64| Rect {
        position: LogicalPosition::new(0.0, BAR).into(),
        size: LogicalSize::new(w, (h - BAR).max(1.0)).into(),
    };

    let proxy = event_loop.create_proxy();
    let toolbar = WebViewBuilder::with_web_context(&mut ctx)
        .with_bounds(bar_rect(size.width))
        .with_html(include_str!("toolbar.html"))
        .with_ipc_handler(move |req| {
            let _ = proxy.send_event(Msg::Toolbar(req.body().clone()));
        })
        .build_as_child(&window)
        .unwrap();

    let proxy = event_loop.create_proxy();
    let page = WebViewBuilder::with_web_context(&mut ctx)
        .with_bounds(page_rect(size.width, size.height))
        .with_url(search_url("dls", ""))
        .with_new_window_req_handler(move |url| {
            if url.starts_with("https://") {
                let _ = proxy.send_event(Msg::Open(url));
            }
            false
        })
        .build_as_child(&window)
        .unwrap();

    let _ = toolbar.focus();
    let mut placed: Option<(i32, i32, u32, u32)> = None;
    let mut shown = true;
    let mut topmost = true;

    event_loop.run(move |event, _, flow| {
        match event {
            Event::NewEvents(StartCause::Init) | Event::NewEvents(StartCause::ResumeTimeReached { .. }) => unsafe {
                if IsWindow(game) == 0 {
                    *flow = ControlFlow::Exit;
                    return;
                }
                let want_shown = IsIconic(game) == 0;
                if want_shown != shown {
                    shown = want_shown;
                    window.set_visible(shown);
                }
                let fg = GetForegroundWindow();
                let want_top = fg == game || fg == me;
                if want_top != topmost {
                    topmost = want_top;
                    window.set_always_on_top(topmost);
                }
                let mut r: RECT = std::mem::zeroed();
                if shown && GetWindowRect(game, &mut r) != 0 {
                    let gw = (r.right - r.left) as f64;
                    let gh = (r.bottom - r.top) as f64;
                    let s = window.scale_factor();
                    let w = (gw * 0.33).clamp(340.0 * s, 620.0 * s).min(gw);
                    // leave the game's bottom bar (MENU / CLEAN / SEARCH) uncovered
                    let h = gh * 0.88;
                    let next = (r.right - w as i32, r.top + (gh * 0.035) as i32, w as u32, h as u32);
                    if placed != Some(next) {
                        placed = Some(next);
                        window.set_outer_position(PhysicalPosition::new(next.0, next.1));
                        window.set_inner_size(PhysicalSize::new(next.2, next.3));
                    }
                }
            },
            Event::WindowEvent { event: WindowEvent::Resized(px), .. } => {
                let l = px.to_logical::<f64>(window.scale_factor());
                let _ = toolbar.set_bounds(bar_rect(l.width));
                let _ = page.set_bounds(page_rect(l.width, l.height));
            }
            Event::WindowEvent { event: WindowEvent::CloseRequested, .. } => {
                *flow = ControlFlow::Exit;
                return;
            }
            Event::UserEvent(Msg::Open(url)) => {
                let _ = page.load_url(&url);
            }
            Event::UserEvent(Msg::Toolbar(m)) => {
                let mut parts = m.splitn(3, '\n');
                match parts.next() {
                    Some("close") => {
                        unsafe { SetForegroundWindow(game) };
                        *flow = ControlFlow::Exit;
                        return;
                    }
                    Some("back") => {
                        let _ = page.evaluate_script("history.back()");
                    }
                    Some("go") => {
                        let tab = parts.next().unwrap_or("");
                        let q = parts.next().unwrap_or("");
                        let _ = page.load_url(&search_url(tab, q));
                    }
                    _ => {}
                }
            }
            _ => {}
        }
        if *flow != ControlFlow::Exit {
            *flow = ControlFlow::WaitUntil(Instant::now() + Duration::from_millis(150));
        }
    });
}
