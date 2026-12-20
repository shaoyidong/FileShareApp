//! 最小 C ABI 适配层：用上游 `localsend` rust core 的 DTO 实现一条协议探针，
//! 供 C# `FileShare.LocalSend.Native.LocalSendNativeBridge` 通过 `[LibraryImport]` 调用。
//!
//! ABI 约定（v1）：
//! - `ls_ffi_abi_version() -> u32`：返回 ABI 版本（当前为 1）。
//! - `ls_ffi_serialize_register(alias, port, fingerprint, https) -> *mut c_char`：
//!   用上游 `RegisterDtoV2` + `serde_json` 序列化 v2 注册报文；返回堆分配的 UTF-8 C 字符串，
//!   失败返回 NULL。
//! - `ls_ffi_free_string(*mut c_char)`：释放上面返回的字符串。
//!
//! 所有入参均为 NUL 结尾 UTF-8 字符串；跨越 FFI 边界的 panic 统一捕获并降级为 NULL，
//! 不向调用方传播。

use std::ffi::{CStr, CString};
use std::os::raw::c_char;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::ptr;

use localsend::http::dto_v2::RegisterDtoV2;
use localsend::model::discovery::{DeviceType, ProtocolType, PROTOCOL_VERSION_V2};

/// 当前 C ABI 版本，C# 侧 `LocalSendNativeBridge.ExpectedAbiVersion` 与之对应。
pub const ABI_VERSION: u32 = 1;

fn read_utf8(ptr: *const c_char) -> Option<String> {
    if ptr.is_null() {
        return None;
    }
    // SAFETY: 调用方保证传入的是有效 NUL 结尾字符串（C# 侧由 LibraryImport 生成封送代码）。
    let value = unsafe { CStr::from_ptr(ptr) }.to_str().ok()?;
    Some(value.to_owned())
}

#[no_mangle]
pub extern "C" fn ls_ffi_abi_version() -> u32 {
    ABI_VERSION
}

#[no_mangle]
pub extern "C" fn ls_ffi_free_string(ptr: *mut c_char) {
    if !ptr.is_null() {
        // SAFETY: 只能释放由本库通过 CString::into_raw 返回的指针。
        unsafe {
            drop(CString::from_raw(ptr));
        }
    }
}

/// 用上游 localsend 的 `RegisterDtoV2` 序列化一条注册报文（UTF-8 JSON）。
///
/// 参数 `https` 非 0 表示 `https`，否则为 `http`。
/// 返回值须由调用方用 `ls_ffi_free_string` 释放；失败（空指针 / 非 UTF-8 / 序列化失败 / panic）返回 NULL。
#[no_mangle]
pub extern "C" fn ls_ffi_serialize_register(
    alias: *const c_char,
    port: u16,
    fingerprint: *const c_char,
    https: u8,
) -> *mut c_char {
    let result = catch_unwind(AssertUnwindSafe(|| -> Option<String> {
        let alias = read_utf8(alias)?;
        let fingerprint = read_utf8(fingerprint)?;

        let dto = RegisterDtoV2 {
            alias,
            version: PROTOCOL_VERSION_V2.to_owned(),
            device_model: None,
            device_type: Some(DeviceType::Desktop),
            fingerprint,
            port,
            protocol: if https != 0 {
                ProtocolType::Https
            } else {
                ProtocolType::Http
            },
            download: false,
        };

        // 复用上游 re-export 的 serde_json，避免两侧 serde_json 版本不一致。
        localsend::serde_json::to_string(&dto).ok()
    }));

    let json = match result {
        Ok(Some(value)) => value,
        _ => return ptr::null_mut(),
    };

    match CString::new(json) {
        Ok(value) => value.into_raw(),
        Err(_) => ptr::null_mut(),
    }
}
