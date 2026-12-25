# SuperFind

Tìm ứng dụng, file và thư mục trên Windows 10 gần như tức thì, chỉ bằng một từ khoá. Trên máy có 1,27 triệu mục (SSD + HDD), mỗi lần tìm mất khoảng 4–19 ms.

## Cài đặt

Không cần cài thêm gì: trình biên dịch có sẵn trong Windows (.NET Framework 4.8).

1. Chạy `windows/build.cmd` để tạo `SuperFind.exe`.
2. Mở `windows/SuperFind.exe`. Lần đầu app quét các ổ đĩa (khoảng một phút hoặc hơn, tuỳ máy) và tìm được ngay trên phần đã quét.
3. Muốn thấy cả các thư mục bị Windows chặn, bấm **Cấp quyền xem toàn bộ máy**. Một tiến trình phụ quét bằng quyền quản trị rồi thoát; app chính luôn chạy quyền thường.

## Cách dùng

| Phím | Tác dụng |
|---|---|
| Alt+Space | Gọi / ẩn cửa sổ (nếu phím này đã bị chiếm: Ctrl+Shift+Space) |
| Enter | Mở |
| Ctrl+Enter | Mở thư mục chứa |
| Ctrl+C | Chép đường dẫn |
| Tab | Đổi bộ lọc |
| Esc | Ẩn |

- Không cần gõ dấu: `bao cao` tìm ra "Báo cáo".
- Nhiều từ: mỗi từ phải có trong tên file hoặc tên thư mục cha.
- `"cụm từ"` tìm đúng cụm; `.pdf` tìm theo đuôi.
- Chuột phải vào icon ở khay hệ thống để bật khởi động cùng Windows, quét lại hoặc thoát.

## Cách hoạt động

- `windows/src/Indexer.cs`: quét ổ đĩa, sau đó đọc nhật ký thay đổi NTFS (USN journal) để biết thư mục nào vừa đổi và chỉ liệt kê lại thư mục đó.
- `windows/src/FileIndex.cs`: giữ mọi tên file trong các mảng phẳng trong RAM, quét song song và chấm điểm.
- `windows/src/Shell.cs`: danh sách ứng dụng, icon, mở file.
- `windows/src/Glass.cs`: tấm kính, bóng đổ, ô gõ chữ trong suốt.
- `windows/src/Ui.cs`, `windows/src/Program.cs`: giao diện và khởi động.

Chỉ mục lưu ở `%LocalAppData%\SuperFind`. App không gửi gì ra mạng.

## Giao diện kính

Lấy cảm hứng từ Liquid Glass của Apple: chỉ một tấm kính nổi, nội dung nằm thẳng trên đó, chưa gõ gì thì chỉ là một thanh tìm kiếm.

- Windows không có sẵn hiệu ứng này nên app tự dựng (`windows/src/Glass.cs`). Mỗi lần mở, app chụp phần màn hình phía sau cửa sổ, làm mờ và bẻ cong ở viền. Ảnh gốc chỉ nằm trong RAM và bị bỏ khi cửa sổ ẩn. Nền không chuyển động theo khi cửa sổ đang mở.
- Kính tự đậm lên khi hình nền làm chữ khó đọc; kiểm thử yêu cầu tương phản tối thiểu 4,5:1. Tắt "Transparency effects" trong Settings → Personalization → Colors thì app dùng nền đặc.

## Giới hạn

- Tìm theo tên, không tìm nội dung bên trong file.
- Chỉ quét ổ cố định, không quét USB, ổ gắn ngoài và ổ mạng.
- Ổ không có nhật ký NTFS (exFAT, FAT32) được so lại mỗi 15 phút.
- Thay đổi trong các thư mục bị chặn chỉ cập nhật khi quét lại bằng quyền quản trị.

## Kiểm thử

Chạy `windows/test.cmd`. Kiểm thử tạo và chuyển file thật, chỉ trong thư mục `test-work`.
