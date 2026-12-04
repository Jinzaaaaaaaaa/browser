use adblock::{
    lists::{FilterFormat, FilterSet, ParseOptions},
    request::Request,
    resources::{InMemoryResourceStorage, PermissionMask, Resource},
    Engine,
};
use std::{
    collections::HashMap,
    ffi::{c_char, c_void, CStr, CString},
    net::IpAddr,
    panic::{catch_unwind, AssertUnwindSafe},
    sync::{
        atomic::{AtomicUsize, Ordering},
        Mutex, OnceLock, RwLock,
    },
};

const INVALID: i32 = -1;
const WRONG_STATE: i32 = -2;
const INTERNAL_ERROR: i32 = -3;
const MAX_FILTER_BYTES: usize = 64 * 1024 * 1024;
const MAX_RESOURCES_BYTES: usize = 64 * 1024 * 1024;
const MAX_DOM_JSON_BYTES: usize = 1024 * 1024;

enum State {
    Loading { filters: FilterSet, resources: Vec<Resource> },
    Ready(Engine),
    Failed,
}

static ENGINES: OnceLock<RwLock<HashMap<usize, State>>> = OnceLock::new();
static NEXT_HANDLE: AtomicUsize = AtomicUsize::new(1);
static STRINGS: OnceLock<Mutex<HashMap<usize, CString>>> = OnceLock::new();

fn engines() -> &'static RwLock<HashMap<usize, State>> {
    ENGINES.get_or_init(|| RwLock::new(HashMap::new()))
}

fn guarded(action: impl FnOnce() -> i32) -> i32 {
    catch_unwind(AssertUnwindSafe(action)).unwrap_or(INTERNAL_ERROR)
}

fn owned_json(action: impl FnOnce() -> Result<serde_json::Value, i32>) -> *mut c_char {
    catch_unwind(AssertUnwindSafe(|| {
        let json = action().ok()?;
        let value = CString::new(serde_json::to_string(&json).ok()?).ok()?;
        let ptr = value.as_ptr() as *mut c_char;
        STRINGS.get_or_init(|| Mutex::new(HashMap::new())).lock().ok()?.insert(ptr as usize, value);
        Some(ptr)
    }))
    .ok()
    .flatten()
    .unwrap_or(std::ptr::null_mut())
}

unsafe fn utf8_buffer<'a>(value: *const u8, length: usize, maximum: usize) -> Result<&'a str, i32> {
    if value.is_null() || length > maximum || length > isize::MAX as usize {
        return Err(INVALID);
    }
    std::str::from_utf8(std::slice::from_raw_parts(value, length)).map_err(|_| INVALID)
}

unsafe fn dom_values(value: *const c_char) -> Result<Vec<String>, i32> {
    let text = utf8_string(value)?;
    if text.len() > MAX_DOM_JSON_BYTES {
        return Err(INVALID);
    }
    let values: Vec<String> = serde_json::from_str(text).map_err(|_| INVALID)?;
    if values.len() > 20_000 || values.iter().any(|value| value.len() > 4096) {
        return Err(INVALID);
    }
    Ok(values)
}

// The caller owns each input buffer and must keep it readable until the call returns.
unsafe fn utf8_string<'a>(value: *const c_char) -> Result<&'a str, i32> {
    if value.is_null() {
        return Err(INVALID);
    }
    CStr::from_ptr(value).to_str().map_err(|_| INVALID)
}

#[no_mangle]
pub extern "C" fn sb_adblock_create() -> *mut c_void {
    catch_unwind(|| {
        let id = NEXT_HANDLE
            .try_update(Ordering::Relaxed, Ordering::Relaxed, |id| id.checked_add(1))
            .ok()?;
        engines()
            .write()
            .ok()?
            .insert(id, State::Loading { filters: FilterSet::new(false), resources: Vec::new() });
        Some(id as *mut c_void)
    })
    .ok()
    .flatten()
    .unwrap_or(std::ptr::null_mut())
}

#[no_mangle]
pub unsafe extern "C" fn sb_adblock_add_filter_list(
    handle: *mut c_void,
    utf8: *const u8,
    length: usize,
) -> i32 {
    sb_adblock_add_filter_list_with_permissions(handle, utf8, length, 0)
}

#[no_mangle]
pub unsafe extern "C" fn sb_adblock_add_filter_list_with_permissions(
    handle: *mut c_void,
    utf8: *const u8,
    length: usize,
    permissions: u8,
) -> i32 {
    guarded(|| {
        let text = match utf8_buffer(utf8, length, MAX_FILTER_BYTES) {
            Ok(text) => text,
            Err(_) => return INVALID,
        };
        let mut registry = match engines().write() {
            Ok(registry) => registry,
            Err(_) => return INTERNAL_ERROR,
        };
        match registry.get_mut(&(handle as usize)) {
            Some(State::Loading { filters, .. }) => {
                let first_rule = text.lines().map(str::trim).find(|line| {
                    !line.is_empty() &&
                    !line.starts_with('#') &&
                    !line.starts_with('!') &&
                    !line.starts_with('[')
                });
                let is_hosts = first_rule.is_some_and(|line| {
                    let mut tokens = line.split_whitespace();
                    tokens.next().is_some_and(|token| token.parse::<IpAddr>().is_ok()) &&
                        tokens.next().is_some()
                });
                let options = ParseOptions {
                    format: if is_hosts { FilterFormat::Hosts } else { FilterFormat::Standard },
                    permissions: PermissionMask::from_bits(permissions),
                    ..ParseOptions::default()
                };
                filters.add_filter_list(text.to_owned(), options);
                0
            }
            Some(_) => WRONG_STATE,
            None => INVALID,
        }
    })
}

#[no_mangle]
pub unsafe extern "C" fn sb_adblock_set_resources(
    handle: *mut c_void,
    utf8: *const u8,
    length: usize,
) -> i32 {
    guarded(|| {
        let text = match utf8_buffer(utf8, length, MAX_RESOURCES_BYTES) {
            Ok(text) => text,
            Err(error) => return error,
        };
        let resources: Vec<Resource> = match serde_json::from_str(text) {
            Ok(resources) => resources,
            Err(_) => return INVALID,
        };
        let mut validation = InMemoryResourceStorage::default();
        for resource in &resources {
            if resource.name.is_empty() || validation.add_resource(resource.clone()).is_err() {
                return INVALID;
            }
        }
        let mut registry = match engines().write() {
            Ok(registry) => registry,
            Err(_) => return INTERNAL_ERROR,
        };
        match registry.get_mut(&(handle as usize)) {
            Some(State::Loading { resources: current, .. }) => {
                *current = resources;
                0
            }
            Some(_) => WRONG_STATE,
            None => INVALID,
        }
    })
}

#[no_mangle]
pub extern "C" fn sb_adblock_finish(handle: *mut c_void) -> i32 {
    guarded(|| {
        let key = handle as usize;
        let extracted = {
            let mut registry = match engines().write() {
                Ok(registry) => registry,
                Err(_) => return INTERNAL_ERROR,
            };
            let state = match registry.get_mut(&key) {
                Some(state) => state,
                None => return INVALID,
            };
            if !matches!(state, State::Loading { .. }) {
                return WRONG_STATE;
            }
            std::mem::replace(state, State::Failed)
        };

        if let State::Loading { filters, resources } = extracted {
            let mut engine = Engine::new_with_filter_set(filters);
            engine.use_resources(resources);
            let mut registry = match engines().write() {
                Ok(registry) => registry,
                Err(_) => return INTERNAL_ERROR,
            };
            if let Some(slot @ State::Failed) = registry.get_mut(&key) {
                *slot = State::Ready(engine);
                drop(registry);
                0
            } else {
                drop(registry);
                drop(engine);
                INVALID
            }
        } else {
            WRONG_STATE
        }
    })
}

#[no_mangle]
pub unsafe extern "C" fn sb_adblock_check(
    handle: *mut c_void,
    request_url: *const c_char,
    source_url: *const c_char,
    request_type: *const c_char,
    method: *const c_char,
) -> i32 {
    guarded(|| {
        let args = (
            utf8_string(request_url),
            utf8_string(source_url),
            utf8_string(request_type),
            utf8_string(method),
        );
        let (Ok(url), Ok(source), Ok(kind), Ok(method)) = args else {
            return INVALID;
        };
        let request = match Request::new(url, source, kind, method) {
            Ok(request) => request,
            Err(_) => return INVALID,
        };
        let registry = match engines().read() {
            Ok(registry) => registry,
            Err(_) => return INTERNAL_ERROR,
        };
        match registry.get(&(handle as usize)) {
            Some(State::Ready(engine)) => {
                let result = engine.check_network_request(&request);
                if result.should_block() {
                    1
                } else if result.exception.is_some() {
                    2
                } else {
                    0
                }
            }
            Some(_) => WRONG_STATE,
            None => INVALID,
        }
    })
}

#[no_mangle]
pub unsafe extern "C" fn sb_adblock_check_json(
    handle: *mut c_void,
    request_url: *const c_char,
    source_url: *const c_char,
    request_type: *const c_char,
    method: *const c_char,
) -> *mut c_char {
    owned_json(|| {
        let kind = utf8_string(request_type)?;
        let is_document = kind.eq_ignore_ascii_case("document") || kind.eq_ignore_ascii_case("subdocument");
        let request = Request::new(
            utf8_string(request_url)?,
            utf8_string(source_url)?,
            kind,
            utf8_string(method)?,
        ).map_err(|_| INVALID)?;
        let registry = engines().read().map_err(|_| INTERNAL_ERROR)?;
        match registry.get(&(handle as usize)) {
            Some(State::Ready(engine)) => {
                let result = engine.check_network_request(&request);
                let csp = if is_document { engine.get_csp_directives(&request) } else { None };
                Ok(serde_json::json!({
                    "should_block": result.should_block(),
                    "exception": result.exception.is_some(),
                    "important": result.important,
                    "redirect": result.redirect,
                    "rewritten_url": result.rewritten_url,
                    "csp": csp,
                }))
            }
            Some(_) => Err(WRONG_STATE),
            None => Err(INVALID),
        }
    })
}

#[no_mangle]
pub unsafe extern "C" fn sb_adblock_cosmetics_json(
    handle: *mut c_void,
    url: *const c_char,
    classes_json: *const c_char,
    ids_json: *const c_char,
) -> *mut c_char {
    owned_json(|| {
        let url = utf8_string(url)?;
        Request::new(url, url, "document", "get").map_err(|_| INVALID)?;
        let classes = dom_values(classes_json)?;
        let ids = dom_values(ids_json)?;
        let registry = engines().read().map_err(|_| INTERNAL_ERROR)?;
        match registry.get(&(handle as usize)) {
            Some(State::Ready(engine)) => {
                let resources = engine.url_cosmetic_resources(url);
                let selectors = if resources.generichide {
                    Vec::new()
                } else {
                    engine.hidden_class_id_selectors(classes, ids, &resources.exceptions)
                };
                Ok(serde_json::json!({
                    "hide_selectors": resources.hide_selectors,
                    "procedural_actions": resources.procedural_actions,
                    "exceptions": resources.exceptions,
                    "injected_script": resources.injected_script,
                    "generichide": resources.generichide,
                    "generic_selectors": selectors,
                }))
            }
            Some(_) => Err(WRONG_STATE),
            None => Err(INVALID),
        }
    })
}

#[no_mangle]
pub extern "C" fn sb_adblock_free_string(value: *mut c_char) {
    let _ = catch_unwind(|| {
        if let Some(strings) = STRINGS.get() {
            if let Ok(mut strings) = strings.lock() {
                strings.remove(&(value as usize));
            }
        }
    });
}

#[no_mangle]
pub extern "C" fn sb_adblock_destroy(handle: *mut c_void) {
    let _ = catch_unwind(|| {
        let removed = engines()
            .write()
            .ok()
            .and_then(|mut registry| registry.remove(&(handle as usize)));
        drop(removed);
    });
}
