// GM 命名管道传输抽象 + 工厂。
// Windows 上用 win32 FFI（gm_pipe_win32.dart）；
// 非 Windows 上返回一个直接报“仅 Windows”的传输——
// 这样 Linux 上 `flutter analyze` / `flutter test` 能正常跑纯逻辑，
// 而管道连通本身只能在 Windows 上验证（见 README“验证情况”）。
import 'dart:io';

import 'gm_pipe_win32.dart';
import 'gm_protocol.dart';

abstract class GmPipeTransport {
  /// 只测管道通不通（服务端在不在跑），不发业务请求。
  Future<bool> probe(String storeJsonPath, {int timeoutSeconds = 2});

  /// 调一次 GM 操作。返回 (成功, data 原始 JSON, 错误信息)。
  Future<GmResult> call(
    String storeJsonPath,
    String operation,
    Object? payload, {
    int timeoutSeconds = 10,
  });
}

class _UnsupportedTransport implements GmPipeTransport {
  @override
  Future<bool> probe(String storeJsonPath, {int timeoutSeconds = 2}) async =>
      false;

  @override
  Future<GmResult> call(
    String storeJsonPath,
    String operation,
    Object? payload, {
    int timeoutSeconds = 10,
  }) async =>
      GmResult.fail('GM 命名管道只支持 Windows：请在 PC 上运行本程序。');
}

/// 连接失败时是否值得重试：管道忙（Windows 错误 231）或暂时不存在
/// （Windows 错误 2）都重试；其他错误（比如权限不足、路径错）立即返回。
/// 2026-12-04 用户实测：服务端是单实例管道，grantMail 先调 characters
/// 再调 mail，两次连接之间服务端刚断开上一个连接、还没建好下一个监听，
/// CreateFile 拿到错误 2；旧代码只在 231 时重试，2 直接报“找不到 GM 管道”。
/// 纯函数，单测覆盖（见 logic_test.dart“GM 管道连接重试”）。
bool gmShouldRetryConnect(int errorCode) =>
    errorCode == 231 || errorCode == 2;

GmPipeTransport createPipeTransport() {
  if (Platform.isWindows) return Win32PipeTransport();
  return _UnsupportedTransport();
}
