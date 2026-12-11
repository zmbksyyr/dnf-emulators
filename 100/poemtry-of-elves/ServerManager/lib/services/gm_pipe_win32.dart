// GM 命名管道的 Windows 实现：win32 包 FFI 直接调 Windows API。
//
// 选型说明（为什么不用别的办法）：
// 1. Dart 标准库（dart:io）在 Windows 上没有命名管道客户端，Socket 只支持
//    TCP/UDP/Unix Domain Socket，连不上 \\.\pipe\DNF100-GM-...。
// 2. win32 包 FFI 调 CreateFileW/ReadFile/WriteFile：纯 Dart 层实现，不用改
//    windows/runner 里的 C++、不用另起 .NET 桥接进程（登录器那套桥接服务
//    是另一回事，管理工具不需要常驻后端），协议帧（4 字节 LE 长度 + UTF-8
//    JSON）与 GmWeb / WinForms 版完全一致。
// 3. 备选 C++ 平台通道（MethodChannel + windows/runner 里写 CreateFile）
//    也能做，但要同时维护 Dart + C++ 两份代码，排错更难；win32 包是
//    pub.dev 上的官方风格绑定（dart-lang 维护的姊妹包），API 稳定。
//
// 限制：win32 6.x 的生成绑定里没有 WaitNamedPipe，所以连接等待不用它，
// 改用 CreateFile 重试循环：管道忙（ERROR_PIPE_BUSY = 231）或暂时不
// 存在（ERROR_FILE_NOT_FOUND = 2，服务端单实例管道在两次监听之间
// 有个短暂空档）时每 100ms 重试一次，直到超时；其他错误立即返回。
// 本文件只在 Windows 上被调用（见 gm_pipe.dart 的工厂函数）；
// Linux 上 import 它只做静态分析，不会打开 kernel32.dll，
// 但实际连通只能在 Windows 上验证（见 README“验证情况”）。
import 'dart:async';
import 'dart:ffi';
import 'dart:typed_data';

import 'package:ffi/ffi.dart';
import 'package:win32/win32.dart';

import 'gm_pipe.dart';
import 'gm_protocol.dart';

/// Windows 命名管道传输（win32 FFI）。
class Win32PipeTransport implements GmPipeTransport {
  static const int _maxResponseBytes = 8 * 1024 * 1024;

  @override
  Future<bool> probe(String storeJsonPath, {int timeoutSeconds = 2}) async {
    final handle = await _connect(
      gmPipeName(storeJsonPath),
      Duration(seconds: timeoutSeconds),
    );
    if (handle == null) return false;
    CloseHandle(handle);
    return true;
  }

  @override
  Future<GmResult> call(
    String storeJsonPath,
    String operation,
    Object? payload, {
    int timeoutSeconds = 10,
  }) async {
    final pipeName = gmPipeName(storeJsonPath);
    final handle = await _connect(pipeName, Duration(seconds: timeoutSeconds));
    if (handle == null) {
      return GmResult.fail(
        '找不到 GM 管道：服务器没在运行，或 store.json 路径和服务器根目录下的 '
        'state\\store.json 不一致。',
      );
    }
    try {
      final frame = buildGmRequestFrame(operation, payload);
      if (!_writeAll(handle, Uint8List.fromList(frame))) {
        return GmResult.fail('写 GM 管道失败。');
      }
      final header = _readExact(handle, 4);
      if (header == null) {
        return GmResult.fail('读 GM 管道回复失败（服务器可能已退出）。');
      }
      final len = header[0] |
          (header[1] << 8) |
          (header[2] << 16) |
          (header[3] << 24);
      if (len <= 0 || len > _maxResponseBytes) {
        return GmResult.fail('GM 回复长度异常。');
      }
      final body = _readExact(handle, len);
      if (body == null) {
        return GmResult.fail('读 GM 管道回复失败（回复不完整）。');
      }
      return parseGmResponse(body);
    } finally {
      CloseHandle(handle);
    }
  }

  /// 打开 \\.\pipe\<name>，管道忙或暂时不存在时重试到 deadline；打不开返回 null。
  /// 同步 FFI 调用之间用 Future.delayed 让出，避免死等占满一个 isolate。
  /// 2026-12-04 用户实测：发邮件时 grantMail 先调 characters 再调 mail，
  /// 两次连接之间服务端（GmPipeHost，单实例管道）刚断开上一个连接、
  /// 还没建好下一个监听，CreateFile 拿到 ERROR_FILE_NOT_FOUND（2）；
  /// 旧代码只在 ERROR_PIPE_BUSY（231）时重试，2 直接返回 null，
  /// 于是报“找不到 GM 管道”，其实服务端一直在跑、管道也通。
  /// 所以 2 和 231 都重试到 deadline（这就是 WaitNamedPipe 干的事，
  /// win32 绑定里没有它，才手写重试循环）。
  Future<HANDLE?> _connect(String pipeName, Duration timeout) async {
    final deadline = DateTime.now().add(timeout);
    final fullName = '\\\\.\\pipe\\$pipeName';
    final namePtr = fullName.toNativeUtf16();
    try {
      while (true) {
        final result = CreateFile(
          PCWSTR(namePtr),
          0x80000000 | 0x40000000, // GENERIC_READ | GENERIC_WRITE
          FILE_SHARE_NONE,
          nullptr,
          OPEN_EXISTING,
          FILE_ATTRIBUTE_NORMAL,
          null,
        );
        if (result.value != INVALID_HANDLE_VALUE) {
          return result.value;
        }
        final code = result.error.code;
        if (!gmShouldRetryConnect(code) ||
            DateTime.now().isAfter(deadline)) {
          return null;
        }
        await Future<void>.delayed(const Duration(milliseconds: 100));
      }
    } finally {
      malloc.free(namePtr);
    }
  }

  bool _writeAll(HANDLE handle, Uint8List bytes) {
    final buf = calloc<Uint8>(bytes.length);
    final written = calloc<Uint32>();
    try {
      buf.asTypedList(bytes.length).setAll(0, bytes);
      var offset = 0;
      while (offset < bytes.length) {
        final r = WriteFile(
          handle,
          buf + offset,
          bytes.length - offset,
          written,
          nullptr,
        );
        if (!r.value || written.value == 0) return false;
        offset += written.value;
      }
      return true;
    } finally {
      calloc.free(buf);
      calloc.free(written);
    }
  }

  /// 读满 n 字节；中途失败/对端关闭返回 null。
  Uint8List? _readExact(HANDLE handle, int n) {
    final buf = calloc<Uint8>(n);
    final read = calloc<Uint32>();
    try {
      var offset = 0;
      while (offset < n) {
        final r = ReadFile(handle, buf + offset, n - offset, read, nullptr);
        if (!r.value || read.value == 0) return null;
        offset += read.value;
      }
      return Uint8List.fromList(buf.asTypedList(n));
    } finally {
      calloc.free(buf);
      calloc.free(read);
    }
  }
}
