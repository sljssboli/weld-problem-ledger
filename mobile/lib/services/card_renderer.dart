import 'dart:async';
import 'dart:io';
import 'dart:ui' as ui;
import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart';
import 'package:image/image.dart' as img;
import 'package:path/path.dart' as p;

import '../globals.dart';
import '../models/models.dart';
import '../models/util.dart';

class CardInput {
  final RecordModel record;
  final List<PhotoMeta> photos;
  final String lineName;
  final String stationName;
  final bool showOperator;
  CardInput({
    required this.record,
    required this.photos,
    required this.lineName,
    required this.stationName,
    this.showOperator = true,
  });
}

/// 分享卡片生成：渲染 1080×1920 白底卡片（线体·工位、状态、时间、问题、照片 2×2、分析/处理、底部信息）。
/// 通过 RepaintBoundary.toImage 逐张生成 JPEG，不依赖服务器、不联网。
class CardRenderer {
  CardRenderer._();
  static final CardRenderer _instance = CardRenderer._();
  static CardRenderer get instance => _instance;

  /// 在指定目录生成卡片 JPEG 文件，逐张生成并写出后释放位图。
  Future<String> renderToFile(CardInput input, Directory outDir, int index) async {
    final key = GlobalKey();
    final completer = _RenderCompleter();
    final overlay = OverlayEntry(builder: (context) {
      return Positioned(
        left: -10000,
        top: 0,
        child: IgnorePointer(
          child: RepaintBoundary(
            key: key,
            child: _CardWidget(input: input, onReady: completer.complete),
          ),
        ),
      );
    });
    final navState = navigatorKey.currentState;
    if (navState == null) throw StateError('界面尚未就绪');
    final overlayState = navState.overlay;
    if (overlayState == null) throw StateError('界面尚未就绪');
    overlayState.insert(overlay);
    try {
      await completer.future.timeout(const Duration(seconds: 6));
      // 等待一帧布局完成
      await Future<void>.delayed(const Duration(milliseconds: 80));
      final boundary = key.currentContext?.findRenderObject() as RenderRepaintBoundary?;
      if (boundary == null) throw StateError('卡片渲染失败');
      final image = await boundary.toImage(pixelRatio: 1.0);
      final bytes = await _encodeJpeg(image);
      image.dispose();
      final file = File(p.join(outDir.path, 'card_${DateTime.now().millisecondsSinceEpoch}_$index.jpg'));
      await file.writeAsBytes(bytes, flush: true);
      return file.path;
    } finally {
      overlay.remove();
    }
  }

  /// 用于测试/预览：直接同步渲染到 1080×1920 画布（使用 CustomPainter，不依赖 Overlay）。
  Future<Uint8List> renderWithPainter(CardInput input) async {
    final recorder = ui.PictureRecorder();
    final canvas = ui.Canvas(recorder, const ui.Rect.fromLTWH(0, 0, 1080, 1920));
    final painter = _CardPainter(input);
    await painter.paintAsync(canvas);
    final picture = recorder.endRecording();
    final image = await picture.toImage(1080, 1920);
    final bytes = await _encodeJpeg(image);
    image.dispose();
    picture.dispose();
    return bytes;
  }
}



Future<Uint8List> _encodeJpeg(ui.Image image) async {
  final byteData = await image.toByteData(format: ui.ImageByteFormat.rawRgba);
  if (byteData == null) throw StateError('卡片编码失败');
  final rgba = byteData.buffer.asUint8List();
  final imgImage = img.Image.fromBytes(width: image.width, height: image.height, bytes: rgba.buffer, numChannels: 4, order: img.ChannelOrder.rgba);
  return Uint8List.fromList(img.encodeJpg(imgImage, quality: 85));
}
class _RenderCompleter {
  final _c = Completer<void>();
  Future<void> get future => _c.future;
  void complete() {
    if (!_c.isCompleted) _c.complete();
  }
}

/// 可见的卡片 Widget（用于 Overlay 渲染）
class _CardWidget extends StatefulWidget {
  final CardInput input;
  final VoidCallback onReady;
  const _CardWidget({required this.input, required this.onReady});
  @override
  State<_CardWidget> createState() => _CardWidgetState();
}

class _CardWidgetState extends State<_CardWidget> {
  final Map<String, Uint8List?> _photoBytes = {};

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    for (final ph in widget.input.photos.take(4)) {
      try {
        final f = File(ph.filePath);
        if (await f.exists()) {
          _photoBytes[ph.id] = await f.readAsBytes();
        }
      } catch (_) {
        _photoBytes[ph.id] = null;
      }
    }
    if (mounted) {
      setState(() {});
      widget.onReady();
    } else {
      widget.onReady();
    }
  }

  @override
  Widget build(BuildContext context) {
    final input = widget.input;
    final r = input.record;
    final statusColor = r.status == RecordStatus.closed ? const Color(0xFF14532D) : const Color(0xFF92400E);
    final statusBg = r.status == RecordStatus.closed ? const Color(0xFFDFF5E4) : const Color(0xFFFFF1D6);
    final photos = input.photos.take(4).toList();
    final timeText = r.occurredEnd != null
        ? '${fmtDateTime(r.occurredStart)} ～ ${fmtDateTime(r.occurredEnd)}'
        : '${fmtDateTime(r.occurredStart)} 起（进行中）';
    return SizedBox(
      width: 1080,
      height: 1920,
      child: Material(
        color: Colors.white,
        child: Padding(
          padding: const EdgeInsets.all(44),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Row(
                children: [
                  Expanded(
                    child: Text('${input.lineName} · ${input.stationName}',
                        style: const TextStyle(fontSize: 46, fontWeight: FontWeight.w700, color: Color(0xFF1F2937))),
                  ),
                  Container(
                    padding: const EdgeInsets.symmetric(horizontal: 22, vertical: 8),
                    decoration: BoxDecoration(color: statusBg, borderRadius: BorderRadius.circular(24)),
                    child: Text(r.status.label, style: TextStyle(fontSize: 30, fontWeight: FontWeight.w700, color: statusColor)),
                  ),
                ],
              ),
              const SizedBox(height: 10),
              Text(timeText, style: const TextStyle(fontSize: 28, color: Color(0xFF4B5563))),
              const SizedBox(height: 22),
              const Divider(height: 2),
              const SizedBox(height: 22),
              Text(r.problem, style: const TextStyle(fontSize: 38, height: 1.4, color: Color(0xFF111827))),
              if (photos.isNotEmpty) ...[
                const SizedBox(height: 26),
                SizedBox(
                  height: 560,
                  child: photos.length == 1
                      ? _photoTile(photos[0], 560, 560)
                      : Wrap(
                          spacing: 16,
                          runSpacing: 16,
                          children: photos.map((ph) => _photoTile(ph, 510, 260)).toList(),
                        ),
                ),
              ],
              const SizedBox(height: 26),
              if (r.analysis.trim().isNotEmpty) ...[
                const Text('简单分析', style: TextStyle(fontSize: 26, fontWeight: FontWeight.w700, color: Color(0xFF217346))),
                const SizedBox(height: 6),
                Flexible(child: SingleChildScrollView(
                  physics: const NeverScrollableScrollPhysics(),
                  child: Text(r.analysis, style: const TextStyle(fontSize: 32, height: 1.4, color: Color(0xFF111827))),
                )),
                const SizedBox(height: 18),
              ],
              if (r.resolution.trim().isNotEmpty) ...[
                const Text('处理过程与解决方式', style: TextStyle(fontSize: 26, fontWeight: FontWeight.w700, color: Color(0xFF217346))),
                const SizedBox(height: 6),
                Flexible(child: SingleChildScrollView(
                  physics: const NeverScrollableScrollPhysics(),
                  child: Text(r.resolution, style: const TextStyle(fontSize: 32, height: 1.4, color: Color(0xFF111827))),
                )),
              ],
              const Spacer(),
              const Divider(height: 2),
              const SizedBox(height: 12),
              Row(
                children: [
                  Expanded(
                    child: Text(
                      [
                        if (input.showOperator && r.operatorLabel.isNotEmpty) '记录人：${r.operatorLabel}',
                        '记录时间：${fmtDateTime(r.createdAt)}',
                      ].join('   ·   '),
                      style: const TextStyle(fontSize: 24, color: Color(0xFF6B7280)),
                    ),
                  ),
                  Text('${r.id.substring(0, 8)} · 手机端导出', style: const TextStyle(fontSize: 24, color: Color(0xFF6B7280))),
                ],
              ),
            ],
          ),
        ),
      ),
    );
  }

  Widget _photoTile(PhotoMeta ph, double w, double h) {
    final bytes = _photoBytes[ph.id];
    return ClipRRect(
      borderRadius: BorderRadius.circular(10),
      child: Container(
        width: w,
        height: h,
        color: const Color(0xFFF3F4F6),
        child: bytes == null
            ? const Center(child: Text('照片缺失', style: TextStyle(fontSize: 28, color: Color(0xFF6B7280))))
            : Image.memory(bytes, fit: BoxFit.cover, width: w, height: h, gaplessPlayback: true),
      ),
    );
  }
}

/// CustomPainter 渲染（用于无 Overlay 场景/测试）
class _CardPainter extends CustomPainter {
  final CardInput input;
  _CardPainter(this.input);

  Future<void> paintAsync(Canvas canvas) async {
    final r = input.record;
    final title = '${input.lineName} · ${input.stationName}';
    final statusColor = r.status == RecordStatus.closed ? const Color(0xFF14532D) : const Color(0xFF92400E);
    final statusBg = r.status == RecordStatus.closed ? const Color(0xFFDFF5E4) : const Color(0xFFFFF1D6);
    canvas.drawRect(const Rect.fromLTWH(0, 0, 1080, 1920), Paint()..color = Colors.white);

    var y = 44.0;
    final tp = _text(title, 46, const Color(0xFF1F2937), FontWeight.w700);
    _paint(canvas, tp, 44, y);
    final sp = _text(r.status.label, 30, statusColor, FontWeight.w700);
    final sw = sp.width;
    final badgeRect = RRect.fromRectAndRadius(Rect.fromLTWH(1080 - 44 - sw - 44, y, sw + 44, 52), const Radius.circular(24));
    canvas.drawRRect(badgeRect, Paint()..color = statusBg);
    _paint(canvas, sp, 1080 - 44 - sw - 22, y + 8);
    y += 62;
    final timeText = r.occurredEnd != null
        ? '${fmtDateTime(r.occurredStart)} ～ ${fmtDateTime(r.occurredEnd)}'
        : '${fmtDateTime(r.occurredStart)} 起（进行中）';
    _paint(canvas, _text(timeText, 28, const Color(0xFF4B5563)), 44, y);
    y += 44;
    canvas.drawLine(Offset(44, y), Offset(1080 - 44, y), Paint()..color = const Color(0xFFD1D5DB)..strokeWidth = 2);
    y += 24;
    y = _wrapText(canvas, r.problem, 38, const Color(0xFF111827), 44, y, 1080 - 88, 1.4);

    final photos = input.photos.take(4).toList();
    if (photos.isNotEmpty) {
      y += 18;
      final box = photos.length == 1 ? 480.0 : 240.0;
      for (var i = 0; i < photos.length; i++) {
        final col = i % 2;
        final row = i ~/ 2;
        final x = 44 + col * (box + 16);
        final py = y + row * (box + 16);
        final bytes = await _readFile(photos[i].filePath);
        final rect = Rect.fromLTWH(x, py, box, box);
        if (bytes != null) {
          final img = await decodeImageFromList(bytes);
          canvas.save();
          canvas.clipRRect(RRect.fromRectAndRadius(rect, const Radius.circular(10)));
          canvas.drawImageRect(img, Rect.fromLTWH(0, 0, img.width.toDouble(), img.height.toDouble()), rect, Paint());
          canvas.restore();
        } else {
          canvas.drawRRect(RRect.fromRectAndRadius(rect, const Radius.circular(10)), Paint()..color = const Color(0xFFF3F4F6));
          _paint(canvas, _text('照片缺失', 28, const Color(0xFF6B7280)), x + box / 2 - 55, py + box / 2 - 16);
        }
      }
      final rows = ((photos.length + 1) ~/ 2);
      y += rows * (box + 16) + 10;
    }
    if (r.analysis.trim().isNotEmpty) {
      y += 12;
      _paint(canvas, _text('简单分析', 26, const Color(0xFF217346), FontWeight.w700), 44, y);
      y += 38;
      y = _wrapText(canvas, r.analysis, 32, const Color(0xFF111827), 44, y, 1080 - 88, 1.4, maxY: 1500);
    }
    if (r.resolution.trim().isNotEmpty && y < 1480) {
      y += 12;
      _paint(canvas, _text('处理过程与解决方式', 26, const Color(0xFF217346), FontWeight.w700), 44, y);
      y += 38;
      y = _wrapText(canvas, r.resolution, 32, const Color(0xFF111827), 44, y, 1080 - 88, 1.4, maxY: 1700);
    }
    canvas.drawLine(const Offset(44, 1740), const Offset(1036, 1740), Paint()..color = const Color(0xFFD1D5DB)..strokeWidth = 2);
    final footer = [
      if (input.showOperator && r.operatorLabel.isNotEmpty) '记录人：${r.operatorLabel}',
      '记录时间：${fmtDateTime(r.createdAt)}',
      '${r.id.substring(0, 8)} · 手机端导出',
    ].join('   ·   ');
    _paint(canvas, _text(footer, 23, const Color(0xFF6B7280)), 44, 1768);
  }

  Future<Uint8List?> _readFile(String path) async {
    try {
      final f = File(path);
      if (await f.exists()) return await f.readAsBytes();
    } catch (_) {
      // ignore
    }
    return null;
  }

  TextPainter _text(String s, double size, Color color, [FontWeight weight = FontWeight.normal]) {
    final tp = TextPainter(
      text: TextSpan(text: s, style: TextStyle(fontSize: size, color: color, fontWeight: weight)),
      textDirection: TextDirection.ltr,
    )..layout();
    return tp;
  }

  void _paint(Canvas canvas, TextPainter tp, double x, double y) => tp.paint(canvas, Offset(x, y));

  double _wrapText(Canvas canvas, String text, double size, Color color, double x, double y, double maxWidth, double lineHeight, {double? maxY}) {
    final tp = TextPainter(
      text: TextSpan(text: text, style: TextStyle(fontSize: size, color: color, height: lineHeight)),
      textDirection: TextDirection.ltr,
      maxLines: maxY != null ? ((maxY - y) / (size * lineHeight)).floor().clamp(1, 100) : null,
      ellipsis: '（已截断，详见原记录）',
    )..layout(maxWidth: maxWidth);
    tp.paint(canvas, Offset(x, y));
    return y + tp.height + 8;
  }

  @override
  void paint(Canvas canvas, Size size) {}

  @override
  bool shouldRepaint(covariant _CardPainter oldDelegate) => true;
}
