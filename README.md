# Hệ thống Quản lý Trung tâm Dạy học (EduViet)

Đồ án môn **Công nghệ phần mềm** — Khoa Công nghệ Thông tin, Trường Đại học Sài Gòn.

- **Giảng viên hướng dẫn:** TS. Phùng Thái Thiên Trang
- **Nhóm sinh viên thực hiện:**
  - `3123411251` — Tôn Quyền *(Nhóm trưởng)*
  - `3123411115` — Lý Minh Huy
  - `3123411213` — Trần Ngọc Phương Nhi
  - `3123411263` — Nguyễn Minh Tài

---

## Công nghệ sử dụng

- **Backend:** `.NET 10.0`, ASP.NET Core MVC (`Areas`), Entity Framework Core 8 + Npgsql (PostgreSQL / Supabase), QuestPDF
- **Frontend:** HTML5, CSS3 Design System, Vanilla JavaScript
- **Xác thực & phân quyền:** 3 Cookie Authentication Scheme độc lập (`Admin`, `Teacher`, `Student`)
- **Báo cáo & dữ liệu:** Xuất/nhập Excel (`.xlsx` OpenXML), xuất báo cáo / hóa đơn / bảng điểm PDF (`QuestPDF`), công cụ đồng bộ PostgreSQL cục bộ thuần Npgsql (`LocalDatabaseSyncTool`)

---

## Các phân hệ chính

- **Quản trị viên (Admin):** Dashboard KPI, quản lý người dùng & giảng viên (kèm mức lương), phòng học & ca học, đào tạo 3 cấp (Khoa/Môn học – Khóa học – Lớp học) & xếp lịch trực quan 2 cột chống trùng, hóa đơn Main–Sub 50/50, khuyến mãi & voucher, xét duyệt đề thi, tìm kiếm thông minh (`AND`/`OR`/loại trừ) & lọc đa chọn, báo cáo Thu–Chi theo Tháng/Quý/Năm, nhập/xuất Excel và xuất PDF.
- **Giảng viên (Teacher):** Xem lịch giảng dạy & lớp phụ trách, biên soạn bài giảng, ngân hàng câu hỏi & đề thi, chấm bài tự luận và quản lý bảng điểm có lưu vết lịch sử sửa điểm.
- **Học viên (Student):** Đăng ký tài khoản, tìm kiếm & đăng ký lớp học kèm ưu đãi 2 tầng (giảm giá khóa học + ví voucher), xem/in hóa đơn, theo dõi lịch học, học bài giảng, ôn tập Flashcards và thi trực tuyến chấm tự động.

---

## Cấu trúc thư mục chính

```text
cnpm/
├── Areas/
│   ├── Admin/                 # Controllers, ViewModels & Views (16 trang)
│   ├── Teacher/               # Controllers, ViewModels & Views (10 trang)
│   └── Student/               # Controllers, Services, ViewModels & Views (17 trang)
├── Controllers/               # AccountController, HomeController
├── Data/
│   ├── ApplicationDbContext.cs    # Ánh xạ 26 bảng PostgreSQL
│   ├── HtmlRouteMiddleware.cs     # Định tuyến các trang giao diện HTML
│   └── LocalDatabaseSyncTool.cs   # Xuất/nạp PostgreSQL (Supabase ↔ Local)
├── Database/
│   └── local_full_backup.sql      # Bản sao lưu cấu trúc & dữ liệu (26 bảng)
├── Models/Entities/           # 26 lớp Entity ánh xạ 1-1 với CSDL
├── Services/                  # Xác thực đa cổng, chấm điểm tự động & chạy nền
├── wwwroot/                   # CSS Design System, JS dùng chung, thư viện & hình ảnh
├── index.html                 # Trang chủ công khai
├── login.html                 # Đăng nhập Học viên
├── register.html              # Đăng ký tài khoản Học viên
├── teacher-login.html         # Đăng nhập Giảng viên
├── admin-login.html           # Đăng nhập Quản trị viên
├── appsettings.json           # Cấu hình kết nối mặc định (Supabase)
├── appsettings.Local.example.json # Mẫu cấu hình PostgreSQL Local
└── Program.cs                 # Khởi tạo ứng dụng, DI & định tuyến
```

---

## Hướng dẫn cài đặt và chạy dự án

### Yêu cầu môi trường
- **.NET 10 SDK**
- **PostgreSQL 16+** *(chỉ cần khi chạy bằng cơ sở dữ liệu local)*

### Cách 1: Chạy trực tiếp với Supabase
Cấu hình mặc định trong `appsettings.json` kết nối thẳng tới Supabase:
```powershell
dotnet run
```

### Cách 2: Chạy bằng PostgreSQL Local
1. Copy file mẫu `appsettings.Local.example.json` thành `appsettings.Local.json` và cập nhật mật khẩu PostgreSQL trên máy:
   ```json
   {
     "ConnectionStrings": {
       "DefaultConnection": "Host=localhost;Port=5432;Database=eduviet_local;Username=postgres;Password=YOUR_LOCAL_PASSWORD"
     }
   }
   ```
2. Tạo database trống `eduviet_local` trong PostgreSQL (bằng pgAdmin hoặc `psql`):
   ```powershell
   psql -U postgres -c "CREATE DATABASE eduviet_local;"
   ```
3. Nạp cấu trúc và dữ liệu từ `Database/local_full_backup.sql` vào local rồi chạy ứng dụng:
   ```powershell
   dotnet run -- --import-local-db
   dotnet run
   ```

> **Ghi chú đồng bộ:** Khi chưa có `appsettings.Local.json`, bạn có thể trích xuất bản sao lưu mới nhất từ Supabase ra `Database/local_full_backup.sql` bằng lệnh:
> ```powershell
> dotnet run -- --export-local-db
> ```
> Để chuyển lại sang Supabase, chỉ cần xóa hoặc đổi tên tạm file `appsettings.Local.json`.

---

## Đường dẫn truy cập các cổng

Sau khi chạy `dotnet run`, mở trình duyệt tại địa chỉ hiển thị trên terminal (mặc định `http://localhost:5000` hoặc cổng HTTPS tương ứng):

| Chức năng | Đường dẫn |
| :--- | :--- |
| Trang chủ công khai | `/` |
| Đăng nhập Học viên | `/login.html` |
| Đăng ký tài khoản Học viên | `/register.html` |
| Đăng nhập Giảng viên | `/teacher-login.html` |
| Đăng nhập Quản trị viên | `/admin-login.html` |
