# SuperFind

Tìm ứng dụng, file và thư mục trên Windows 10 và macOS 13+ gần như tức thì, chỉ bằng một từ khoá. Trên máy Windows có 1,27 triệu mục (SSD + HDD), mỗi lần tìm mất khoảng 4–19 ms.

## Cài đặt trên Windows

Không cần cài thêm gì: trình biên dịch có sẵn trong Windows (.NET Framework 4.8).

1. Chạy `windows/build.cmd` để tạo `SuperFind.exe`.
2. Mở `windows/SuperFind.exe`. Lần đầu app quét các ổ đĩa (khoảng một phút hoặc hơn, tuỳ máy) và tìm được ngay trên phần đã quét.
3. Muốn thấy cả các thư mục bị Windows chặn, bấm **Cấp quyền xem toàn bộ máy**. Một tiến trình phụ quét bằng quyền quản trị rồi thoát; app chính luôn chạy quyền thường.

## Cài đặt trên macOS

> Bản macOS được build và kiểm thử tự động trên máy Mac của GitHub, nhưng chưa được dùng thử bằng tay.

1. Cài Command Line Tools: `xcode-select --install`.
2. Chạy `bash macos/build.sh`, rồi kéo `macos/build/SuperFind.app` vào thư mục Applications và mở.
3. App sẽ hỏi quyền **Truy cập toàn bộ ổ đĩa**. Bật SuperFind trong Cài đặt hệ thống rồi mở lại app. Không cấp thì app chỉ quét phần được phép.

App chỉ ký tạm (ad-hoc): mỗi lần build lại phải xoá SuperFind khỏi danh sách quyền (nút −) rồi thêm lại, và mang sang máy Mac khác thì macOS sẽ chặn lần mở đầu tiên.

Phím trên Mac: ⌥Space gọi / ẩn, ↩ mở, ⌘↩ hiện trong Finder, ⌘C chép đường dẫn, ⇥ đổi bộ lọc, esc ẩn. Đổi phím gọi trong menu kính lúp → Phím gọi nhanh.

## Cách dùng (Windows)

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
- `windows/src/Ui.cs`, `windows/src/Program.cs`: giao diện và khởi động.

Bản macOS dùng cùng cách tìm và chấm điểm (`macos/Core`), nhưng theo dõi thay đổi bằng FSEvents và có giao diện AppKit riêng (`macos/App`).

Chỉ mục lưu ở `%LocalAppData%\SuperFind` (Windows) hoặc `~/Library/Application Support/SuperFind` (macOS). App không gửi gì ra mạng.

## Giới hạn

- Tìm theo tên, không tìm nội dung bên trong file.
- Chỉ quét ổ cố định, không quét USB, ổ gắn ngoài và ổ mạng.
- Ổ không có nhật ký NTFS (exFAT, FAT32) được so lại mỗi 15 phút.
- Thay đổi trong các thư mục bị chặn chỉ cập nhật khi quét lại bằng quyền quản trị.

## Kiểm thử

Chạy `windows/test.cmd` hoặc `bash macos/build.sh test`. Kiểm thử tạo và chuyển file thật, chỉ trong thư mục `test-work`.
