-- =====================================================================
-- EDUVIET LOCAL POSTGRESQL FULL BACKUP (SCHEMA + DATA)
-- Nguồn xuất : aws-0-eu-west-1.pooler.supabase.com / postgres (26 bảng trong schema public)
-- Thời điểm  : 2026-12-24 19:53:31 UTC
--
-- HƯỚNG DẪN CHẠY LOCAL POSTGRESQL:
--   Cách 1 (CLI dự án):
--     1. Tạo DB rỗng trên PostgreSQL local: CREATE DATABASE eduviet_local;
--     2. Sao chép appsettings.Local.example.json -> appsettings.Local.json và điền mật khẩu local.
--     3. Chạy lệnh: dotnet run -- --import-local-db
--   Cách 2 (psql trực tiếp):
--     psql -U postgres -d eduviet_local -f Database/local_full_backup.sql
-- =====================================================================

BEGIN;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SET check_function_bodies = false;
SET search_path = public, pg_catalog;

-- =====================================================================
-- 1. KHỞI TẠO CẤU TRÚC BẢNG & RÀNG BUỘC (SCHEMA PUBLIC)
-- =====================================================================

CREATE TABLE IF NOT EXISTS public.users (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    email character varying(255) NOT NULL,
    password character varying(255) NOT NULL,
    full_name character varying(100) NOT NULL,
    avatar_url character varying(500),
    role character varying(20) DEFAULT 'student'::character varying NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone DEFAULT now(),
    updated_at timestamp with time zone DEFAULT now(),
    phone_number character varying(50),
    CONSTRAINT users_pkey PRIMARY KEY (id),
    CONSTRAINT users_email_key UNIQUE (email),
    CONSTRAINT users_role_check CHECK (role::text = ANY (ARRAY['admin'::character varying, 'teacher'::character varying, 'student'::character varying]::text[]))
);

CREATE TABLE IF NOT EXISTS public.subjects (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    name character varying(100) NOT NULL,
    description text,
    is_active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone DEFAULT now(),
    updated_at timestamp with time zone DEFAULT now(),
    CONSTRAINT subjects_pkey PRIMARY KEY (id)
);

CREATE TABLE IF NOT EXISTS public.classrooms (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    name character varying(100) NOT NULL,
    location character varying(255),
    capacity integer,
    description text,
    is_active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone DEFAULT now(),
    CONSTRAINT classrooms_pkey PRIMARY KEY (id)
);

CREATE TABLE IF NOT EXISTS public.time_slots (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    name character varying(50) NOT NULL,
    start_time time without time zone NOT NULL,
    end_time time without time zone NOT NULL,
    description character varying(255),
    is_active boolean DEFAULT true NOT NULL,
    CONSTRAINT time_slots_pkey PRIMARY KEY (id)
);

CREATE TABLE IF NOT EXISTS public.vouchers (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    code character varying NOT NULL,
    title character varying NOT NULL,
    description text,
    discount_type character varying NOT NULL,
    discount_value numeric NOT NULL,
    max_discount_amount numeric,
    min_order_amount numeric DEFAULT 0 NOT NULL,
    is_public boolean DEFAULT false NOT NULL,
    usage_limit integer,
    used_count integer DEFAULT 0 NOT NULL,
    valid_from timestamp with time zone NOT NULL,
    valid_until timestamp with time zone NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone DEFAULT now(),
    CONSTRAINT vouchers_pkey PRIMARY KEY (id),
    CONSTRAINT vouchers_code_key UNIQUE (code),
    CONSTRAINT vouchers_discount_type_check CHECK (discount_type::text = ANY (ARRAY['percentage'::character varying::text, 'fixed_amount'::character varying::text])),
    CONSTRAINT vouchers_discount_value_check CHECK (discount_type::text = 'percentage'::text AND discount_value > 0::numeric AND discount_value <= 100::numeric OR discount_type::text = 'fixed_amount'::text AND discount_value > 0::numeric),
    CONSTRAINT vouchers_max_discount_amount_check CHECK (max_discount_amount IS NULL OR max_discount_amount >= 0::numeric),
    CONSTRAINT vouchers_min_order_amount_check CHECK (min_order_amount >= 0::numeric),
    CONSTRAINT vouchers_usage_limit_check CHECK (usage_limit IS NULL OR usage_limit > 0)
);

CREATE TABLE IF NOT EXISTS public.teachers (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    user_id integer NOT NULL,
    bio text,
    qualification character varying(255),
    is_verified boolean DEFAULT false NOT NULL,
    created_at timestamp with time zone DEFAULT now(),
    updated_at timestamp with time zone DEFAULT now(),
    salary numeric DEFAULT 0 NOT NULL,
    CONSTRAINT teachers_pkey PRIMARY KEY (id),
    CONSTRAINT teachers_user_id_key UNIQUE (user_id),
    CONSTRAINT teachers_salary_check CHECK (salary >= 0::numeric),
    CONSTRAINT teachers_user_id_fkey FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.courses (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    subject_id integer NOT NULL,
    title character varying(200) NOT NULL,
    description text,
    thumbnail_url character varying(500),
    level character varying(20),
    price numeric(18,2) DEFAULT 0 NOT NULL,
    is_published boolean DEFAULT false NOT NULL,
    created_at timestamp with time zone DEFAULT now(),
    updated_at timestamp with time zone DEFAULT now(),
    discount_percent smallint DEFAULT 0 NOT NULL,
    CONSTRAINT courses_pkey PRIMARY KEY (id),
    CONSTRAINT courses_discount_percent_check CHECK (discount_percent >= 0 AND discount_percent <= 100),
    CONSTRAINT courses_level_check CHECK (level::text = ANY (ARRAY['advanced'::character varying, 'intermediate'::character varying, 'beginner'::character varying]::text[])),
    CONSTRAINT courses_subject_id_fkey FOREIGN KEY (subject_id) REFERENCES subjects(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.course_classes (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    course_id integer NOT NULL,
    class_code character varying(50) NOT NULL,
    class_name character varying(200),
    start_date date NOT NULL,
    end_date date NOT NULL,
    max_students integer,
    price numeric(18,2),
    status character varying(20) DEFAULT 'upcoming'::character varying NOT NULL,
    created_at timestamp with time zone DEFAULT now(),
    updated_at timestamp with time zone DEFAULT now(),
    CONSTRAINT course_classes_pkey PRIMARY KEY (id),
    CONSTRAINT course_classes_class_code_key UNIQUE (class_code),
    CONSTRAINT course_classes_status_check CHECK (status::text = ANY (ARRAY['cancelled'::character varying, 'completed'::character varying, 'ongoing'::character varying, 'upcoming'::character varying]::text[])),
    CONSTRAINT course_classes_course_id_fkey FOREIGN KEY (course_id) REFERENCES courses(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.user_vouchers (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    user_id integer NOT NULL,
    voucher_id integer NOT NULL,
    assigned_at timestamp with time zone DEFAULT now() NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    is_used boolean DEFAULT false NOT NULL,
    used_at timestamp with time zone,
    CONSTRAINT user_vouchers_pkey PRIMARY KEY (id),
    CONSTRAINT user_vouchers_user_id_fkey FOREIGN KEY (user_id) REFERENCES users(id),
    CONSTRAINT user_vouchers_voucher_id_fkey FOREIGN KEY (voucher_id) REFERENCES vouchers(id)
);

CREATE TABLE IF NOT EXISTS public.lessons (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    course_id integer NOT NULL,
    title character varying(200) NOT NULL,
    order_index integer NOT NULL,
    content_type character varying(50),
    content text,
    created_at timestamp with time zone DEFAULT now(),
    updated_at timestamp with time zone DEFAULT now(),
    CONSTRAINT lessons_pkey PRIMARY KEY (id),
    CONSTRAINT lessons_content_type_check CHECK (content_type::text = ANY (ARRAY['quiz'::character varying, 'writing'::character varying, 'speaking'::character varying, 'reading'::character varying, 'listening'::character varying, 'grammar'::character varying, 'vocabulary'::character varying]::text[])),
    CONSTRAINT lessons_course_id_fkey FOREIGN KEY (course_id) REFERENCES courses(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.questions (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    lesson_id integer,
    question_text text NOT NULL,
    audio_url character varying(500),
    question_type character varying(50) NOT NULL,
    default_points integer DEFAULT 10 NOT NULL,
    created_at timestamp with time zone DEFAULT now(),
    updated_at timestamp with time zone DEFAULT now(),
    CONSTRAINT questions_pkey PRIMARY KEY (id),
    CONSTRAINT questions_question_type_check CHECK (question_type::text = ANY (ARRAY['essay'::character varying, 'pronunciation'::character varying, 'fill_blank'::character varying, 'multiple_choice'::character varying]::text[])),
    CONSTRAINT questions_lesson_id_fkey FOREIGN KEY (lesson_id) REFERENCES lessons(id) ON DELETE SET NULL
);

CREATE TABLE IF NOT EXISTS public.exams (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    course_id integer,
    created_by_teacher_id integer NOT NULL,
    title character varying(200) NOT NULL,
    description text,
    duration_minutes integer NOT NULL,
    pass_score integer DEFAULT 50 NOT NULL,
    max_attempts integer,
    is_published boolean DEFAULT false NOT NULL,
    created_at timestamp with time zone DEFAULT now(),
    updated_at timestamp with time zone DEFAULT now(),
    review_status text,
    CONSTRAINT exams_pkey PRIMARY KEY (id),
    CONSTRAINT exams_check CHECK (review_status IS NULL OR (review_status = ANY (ARRAY['pending'::text, 'rejected'::text])) AND NOT is_published),
    CONSTRAINT exams_course_id_fkey FOREIGN KEY (course_id) REFERENCES courses(id) ON DELETE SET NULL,
    CONSTRAINT exams_created_by_teacher_id_fkey FOREIGN KEY (created_by_teacher_id) REFERENCES teachers(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.class_teachers (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    class_id integer NOT NULL,
    teacher_id integer NOT NULL,
    role character varying(50) DEFAULT 'main'::character varying NOT NULL,
    assigned_at timestamp with time zone DEFAULT now(),
    CONSTRAINT class_teachers_pkey PRIMARY KEY (id),
    CONSTRAINT class_teachers_class_id_teacher_id_key UNIQUE (class_id, teacher_id),
    CONSTRAINT class_teachers_role_check CHECK (role::text = ANY (ARRAY['assistant'::character varying, 'main'::character varying]::text[])),
    CONSTRAINT class_teachers_class_id_fkey FOREIGN KEY (class_id) REFERENCES course_classes(id) ON DELETE CASCADE,
    CONSTRAINT class_teachers_teacher_id_fkey FOREIGN KEY (teacher_id) REFERENCES teachers(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.class_schedules (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    class_id integer NOT NULL,
    classroom_id integer NOT NULL,
    time_slot_id integer NOT NULL,
    day_of_week smallint NOT NULL,
    created_at timestamp with time zone DEFAULT now(),
    CONSTRAINT class_schedules_pkey PRIMARY KEY (id),
    CONSTRAINT class_schedules_class_id_day_of_week_time_slot_id_key UNIQUE (class_id, day_of_week, time_slot_id),
    CONSTRAINT class_schedules_day_of_week_check CHECK (day_of_week >= 1 AND day_of_week <= 7),
    CONSTRAINT class_schedules_class_id_fkey FOREIGN KEY (class_id) REFERENCES course_classes(id) ON DELETE CASCADE,
    CONSTRAINT class_schedules_classroom_id_fkey FOREIGN KEY (classroom_id) REFERENCES classrooms(id) ON DELETE CASCADE,
    CONSTRAINT class_schedules_time_slot_id_fkey FOREIGN KEY (time_slot_id) REFERENCES time_slots(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.class_lessons (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    class_id integer NOT NULL,
    lesson_id integer NOT NULL,
    schedule_id integer,
    teacher_id integer,
    schedule_date date,
    status character varying(20) DEFAULT 'scheduled'::character varying NOT NULL,
    notes text,
    created_at timestamp with time zone DEFAULT now(),
    order_index integer,
    CONSTRAINT class_lessons_pkey PRIMARY KEY (id),
    CONSTRAINT class_lessons_status_check CHECK (status::text = ANY (ARRAY['cancelled'::character varying, 'completed'::character varying, 'scheduled'::character varying]::text[])),
    CONSTRAINT class_lessons_class_id_fkey FOREIGN KEY (class_id) REFERENCES course_classes(id) ON DELETE CASCADE,
    CONSTRAINT class_lessons_lesson_id_fkey FOREIGN KEY (lesson_id) REFERENCES lessons(id) ON DELETE CASCADE,
    CONSTRAINT class_lessons_schedule_id_fkey FOREIGN KEY (schedule_id) REFERENCES class_schedules(id) ON DELETE SET NULL,
    CONSTRAINT class_lessons_teacher_id_fkey FOREIGN KEY (teacher_id) REFERENCES teachers(id) ON DELETE SET NULL
);

CREATE TABLE IF NOT EXISTS public.enrollments (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    user_id integer NOT NULL,
    class_id integer NOT NULL,
    enrolled_at timestamp with time zone DEFAULT now(),
    status character varying(20) DEFAULT 'active'::character varying NOT NULL,
    CONSTRAINT enrollments_pkey PRIMARY KEY (id),
    CONSTRAINT enrollments_user_id_class_id_key UNIQUE (user_id, class_id),
    CONSTRAINT enrollments_status_check CHECK (status::text = ANY (ARRAY['cancelled'::character varying, 'completed'::character varying, 'active'::character varying]::text[])),
    CONSTRAINT enrollments_class_id_fkey FOREIGN KEY (class_id) REFERENCES course_classes(id) ON DELETE CASCADE,
    CONSTRAINT enrollments_user_id_fkey FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.payments (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    user_id integer NOT NULL,
    class_id integer NOT NULL,
    enrollment_id integer,
    transaction_code character varying NOT NULL,
    amount numeric NOT NULL,
    payment_method character varying NOT NULL,
    status character varying DEFAULT 'pending'::character varying NOT NULL,
    paid_at timestamp with time zone,
    note text,
    created_at timestamp with time zone DEFAULT now(),
    updated_at timestamp with time zone DEFAULT now(),
    original_amount numeric DEFAULT 0 NOT NULL,
    course_discount_amount numeric DEFAULT 0 NOT NULL,
    voucher_discount_amount numeric DEFAULT 0 NOT NULL,
    user_voucher_id integer,
    CONSTRAINT payments_pkey PRIMARY KEY (id),
    CONSTRAINT payments_transaction_code_key UNIQUE (transaction_code),
    CONSTRAINT payments_amount_check CHECK (amount >= 0::numeric),
    CONSTRAINT payments_course_discount_amount_check CHECK (course_discount_amount >= 0::numeric),
    CONSTRAINT payments_original_amount_check CHECK (original_amount >= 0::numeric),
    CONSTRAINT payments_payment_method_check CHECK (payment_method::text = ANY (ARRAY['bank_transfer'::character varying::text, 'cash'::character varying::text])),
    CONSTRAINT payments_status_check CHECK (status::text = ANY (ARRAY['refunded'::character varying::text, 'failed'::character varying::text, 'completed'::character varying::text, 'pending'::character varying::text])),
    CONSTRAINT payments_voucher_discount_amount_check CHECK (voucher_discount_amount >= 0::numeric),
    CONSTRAINT payments_class_id_fkey FOREIGN KEY (class_id) REFERENCES course_classes(id),
    CONSTRAINT payments_enrollment_id_fkey FOREIGN KEY (enrollment_id) REFERENCES enrollments(id),
    CONSTRAINT payments_user_id_fkey FOREIGN KEY (user_id) REFERENCES users(id),
    CONSTRAINT payments_user_voucher_id_fkey FOREIGN KEY (user_voucher_id) REFERENCES user_vouchers(id)
);

CREATE TABLE IF NOT EXISTS public.course_reviews (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    user_id integer NOT NULL,
    course_id integer NOT NULL,
    rating smallint NOT NULL,
    comment text,
    created_at timestamp with time zone DEFAULT now(),
    CONSTRAINT course_reviews_pkey PRIMARY KEY (id),
    CONSTRAINT course_reviews_user_id_course_id_key UNIQUE (user_id, course_id),
    CONSTRAINT course_reviews_rating_check CHECK (rating >= 1 AND rating <= 5),
    CONSTRAINT course_reviews_course_id_fkey FOREIGN KEY (course_id) REFERENCES courses(id) ON DELETE CASCADE,
    CONSTRAINT course_reviews_user_id_fkey FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.exam_questions (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    exam_id integer NOT NULL,
    question_id integer NOT NULL,
    points integer DEFAULT 10 NOT NULL,
    order_index integer NOT NULL,
    CONSTRAINT exam_questions_pkey PRIMARY KEY (id),
    CONSTRAINT exam_questions_exam_id_order_index_key UNIQUE (exam_id, order_index),
    CONSTRAINT exam_questions_exam_id_question_id_key UNIQUE (exam_id, question_id),
    CONSTRAINT exam_questions_exam_id_fkey FOREIGN KEY (exam_id) REFERENCES exams(id) ON DELETE CASCADE,
    CONSTRAINT exam_questions_question_id_fkey FOREIGN KEY (question_id) REFERENCES questions(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.flashcards (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    user_id integer NOT NULL,
    word character varying(100) NOT NULL,
    meaning character varying(255) NOT NULL,
    phonetic character varying(100),
    audio_url character varying(500),
    example_sentence text,
    next_review_at timestamp with time zone,
    interval_days integer DEFAULT 1,
    created_at timestamp with time zone DEFAULT now(),
    CONSTRAINT flashcards_pkey PRIMARY KEY (id),
    CONSTRAINT flashcards_user_id_fkey FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.question_answers (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    question_id integer NOT NULL,
    answer_text text,
    reference_audio_url character varying(500),
    is_case_sensitive boolean DEFAULT false NOT NULL,
    CONSTRAINT question_answers_pkey PRIMARY KEY (id),
    CONSTRAINT question_answers_question_id_fkey FOREIGN KEY (question_id) REFERENCES questions(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.question_options (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    question_id integer NOT NULL,
    option_text text NOT NULL,
    is_correct boolean DEFAULT false NOT NULL,
    CONSTRAINT question_options_pkey PRIMARY KEY (id),
    CONSTRAINT question_options_question_id_fkey FOREIGN KEY (question_id) REFERENCES questions(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.user_exams (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    user_id integer NOT NULL,
    exam_id integer NOT NULL,
    attempt_number integer DEFAULT 1 NOT NULL,
    started_at timestamp with time zone DEFAULT now(),
    submitted_at timestamp with time zone,
    total_score integer DEFAULT 0,
    status character varying(20) DEFAULT 'in_progress'::character varying NOT NULL,
    CONSTRAINT user_exams_pkey PRIMARY KEY (id),
    CONSTRAINT user_exams_status_check CHECK (status::text = ANY (ARRAY['failed'::character varying, 'passed'::character varying, 'submitted'::character varying, 'in_progress'::character varying]::text[])),
    CONSTRAINT user_exams_exam_id_fkey FOREIGN KEY (exam_id) REFERENCES exams(id) ON DELETE CASCADE,
    CONSTRAINT user_exams_user_id_fkey FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.user_exam_answers (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    user_exam_id integer NOT NULL,
    question_id integer NOT NULL,
    selected_option_id integer,
    text_answer text,
    score_earned integer DEFAULT 0,
    grading_status character varying(20) DEFAULT 'auto_graded'::character varying NOT NULL,
    graded_by_teacher_id integer,
    graded_at timestamp with time zone,
    feedback text,
    CONSTRAINT user_exam_answers_pkey PRIMARY KEY (id),
    CONSTRAINT user_exam_answers_grading_status_check CHECK (grading_status::text = ANY (ARRAY['graded'::character varying, 'pending_review'::character varying, 'auto_graded'::character varying]::text[])),
    CONSTRAINT user_exam_answers_graded_by_teacher_id_fkey FOREIGN KEY (graded_by_teacher_id) REFERENCES teachers(id) ON DELETE SET NULL,
    CONSTRAINT user_exam_answers_question_id_fkey FOREIGN KEY (question_id) REFERENCES questions(id) ON DELETE CASCADE,
    CONSTRAINT user_exam_answers_selected_option_id_fkey FOREIGN KEY (selected_option_id) REFERENCES question_options(id) ON DELETE SET NULL,
    CONSTRAINT user_exam_answers_user_exam_id_fkey FOREIGN KEY (user_exam_id) REFERENCES user_exams(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS public.grade_changes (
    id bigint GENERATED ALWAYS AS IDENTITY NOT NULL,
    user_exam_id integer NOT NULL,
    answer_id integer NOT NULL,
    class_id integer NOT NULL,
    teacher_id integer NOT NULL,
    teacher_name text NOT NULL,
    question_text text NOT NULL,
    max_score numeric NOT NULL,
    old_score numeric,
    new_score numeric NOT NULL,
    old_feedback text,
    new_feedback text,
    is_revision boolean NOT NULL,
    reason text,
    changed_at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT grade_changes_pkey PRIMARY KEY (id),
    CONSTRAINT grade_changes_check CHECK (new_score >= 0::numeric AND new_score <= max_score),
    CONSTRAINT grade_changes_reason_check CHECK (length(reason) <= 1000),
    CONSTRAINT grade_changes_answer_id_fkey FOREIGN KEY (answer_id) REFERENCES user_exam_answers(id) ON DELETE RESTRICT,
    CONSTRAINT grade_changes_class_id_fkey FOREIGN KEY (class_id) REFERENCES course_classes(id) ON DELETE RESTRICT,
    CONSTRAINT grade_changes_teacher_id_fkey FOREIGN KEY (teacher_id) REFERENCES teachers(id) ON DELETE RESTRICT,
    CONSTRAINT grade_changes_user_exam_id_fkey FOREIGN KEY (user_exam_id) REFERENCES user_exams(id) ON DELETE RESTRICT
);

CREATE TABLE IF NOT EXISTS public.user_progress (
    id integer GENERATED ALWAYS AS IDENTITY NOT NULL,
    user_id integer NOT NULL,
    lesson_id integer NOT NULL,
    score integer DEFAULT 0,
    is_completed boolean DEFAULT false NOT NULL,
    completed_at timestamp with time zone,
    CONSTRAINT user_progress_pkey PRIMARY KEY (id),
    CONSTRAINT user_progress_user_id_lesson_id_key UNIQUE (user_id, lesson_id),
    CONSTRAINT user_progress_lesson_id_fkey FOREIGN KEY (lesson_id) REFERENCES lessons(id) ON DELETE CASCADE,
    CONSTRAINT user_progress_user_id_fkey FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
);

-- =====================================================================
-- 2. CHỈ MỤC BỔ SUNG (INDEXES)
-- =====================================================================
CREATE INDEX IF NOT EXISTS ix_class_lessons_class_lesson ON public.class_lessons USING btree (class_id, lesson_id);
CREATE INDEX IF NOT EXISTS ix_grade_changes_attempt_id ON public.grade_changes USING btree (user_exam_id, id DESC);

-- =====================================================================
-- 3. LÀM SẠCH DỮ LIỆU CŨ TRƯỚC KHI NẠP LẠI (IDEMPOTENT RELOAD)
-- =====================================================================
TRUNCATE TABLE public.user_progress, public.grade_changes, public.user_exam_answers, public.user_exams, public.question_options, public.question_answers, public.flashcards, public.exam_questions, public.course_reviews, public.payments, public.enrollments, public.class_lessons, public.class_schedules, public.class_teachers, public.exams, public.questions, public.lessons, public.user_vouchers, public.course_classes, public.courses, public.teachers, public.vouchers, public.time_slots, public.classrooms, public.subjects, public.users RESTART IDENTITY CASCADE;

-- =====================================================================
-- 4. DỮ LIỆU BẢNG THẬT (THEO THỨ TỰ KHÓA NGOẠI CHA -> CON)
-- =====================================================================

-- Bảng: public.users
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (1, 'admin@english.edu.vn', '123456', 'Nguyễn Quản Trị', NULL, 'admin', TRUE, '2025-01-01T01:00:00.000000Z', '2025-01-01T01:00:00.000000Z', '0901000001');
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (2, 'gv1@english.edu.vn', '123456', 'ThS. Trần Minh Khoa', NULL, 'teacher', TRUE, '2025-01-05T01:00:00.000000Z', '2025-01-05T01:00:00.000000Z', '0902000001');
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (3, 'gv2@english.edu.vn', '123456', 'Lê Thu Hà', NULL, 'teacher', TRUE, '2025-01-06T01:00:00.000000Z', '2025-01-06T01:00:00.000000Z', '0902000002');
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (4, 'gv3@english.edu.vn', '123456', 'Phạm Quốc Bảo', NULL, 'teacher', TRUE, '2025-01-07T01:00:00.000000Z', '2025-01-07T01:00:00.000000Z', '0902000003');
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (5, 'gv4@english.edu.vn', '123456', 'Nguyễn Ngọc Linh', NULL, 'teacher', TRUE, '2025-01-08T01:00:00.000000Z', '2025-01-08T01:00:00.000000Z', '0902000004');
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (6, 'gv5@english.edu.vn', '123456', 'Đặng Hoàng Nam', NULL, 'teacher', TRUE, '2025-01-09T01:00:00.000000Z', '2025-01-09T01:00:00.000000Z', '0902000005');
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (7, 'hv1@english.edu.vn', '123456', 'Nguyễn Minh Anh', NULL, 'student', TRUE, '2025-02-01T02:00:00.000000Z', '2025-02-01T02:00:00.000000Z', '0903000001');
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (8, 'hv2@english.edu.vn', '123456', 'Trần Gia Huy', NULL, 'student', TRUE, '2025-02-10T02:00:00.000000Z', '2025-02-10T02:00:00.000000Z', '0903000002');
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (9, 'hv3@english.edu.vn', '123456', 'Lê Thảo Vy', NULL, 'student', TRUE, '2025-03-05T02:00:00.000000Z', '2025-03-05T02:00:00.000000Z', '0903000003');
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (10, 'hv4@english.edu.vn', '123456', 'Phạm Đức Thịnh', NULL, 'student', TRUE, '2025-06-12T02:00:00.000000Z', '2025-06-12T02:00:00.000000Z', '0903000004');
INSERT INTO public.users (id, email, password, full_name, avatar_url, role, is_active, created_at, updated_at, phone_number) OVERRIDING SYSTEM VALUE VALUES (11, 'hv5@english.edu.vn', '123456', 'Võ Khánh Ngân', NULL, 'student', TRUE, '2026-01-15T02:00:00.000000Z', '2026-01-15T02:00:00.000000Z', '0903000005');

-- Bảng: public.subjects
INSERT INTO public.subjects (id, name, description, is_active, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (1, 'IELTS Academic', 'Lộ trình luyện thi IELTS học thuật từ cơ bản đến 7.5+', TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.subjects (id, name, description, is_active, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (2, 'TOEIC 4 Kỹ Năng', 'Luyện thi TOEIC phục vụ tốt nghiệp và đi làm', TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.subjects (id, name, description, is_active, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (3, 'Tiếng Anh Giao Tiếp', 'Phát âm IPA và phản xạ giao tiếp thực tế', TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.subjects (id, name, description, is_active, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (4, 'Tiếng Anh Thương Mại', 'Giao tiếp công sở, email, họp và đàm phán', TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');

-- Bảng: public.classrooms
INSERT INTO public.classrooms (id, name, location, capacity, description, is_active, created_at) OVERRIDING SYSTEM VALUE VALUES (1, 'P.101', 'Tầng 1 - Cơ sở chính', 20, 'Phòng học tiêu chuẩn có máy chiếu HD', TRUE, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.classrooms (id, name, location, capacity, description, is_active, created_at) OVERRIDING SYSTEM VALUE VALUES (2, 'P.102', 'Tầng 1 - Cơ sở chính', 24, 'Phòng học rộng, bảng tương tác', TRUE, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.classrooms (id, name, location, capacity, description, is_active, created_at) OVERRIDING SYSTEM VALUE VALUES (3, 'P.201', 'Tầng 2 - Cơ sở chính', 18, 'Phòng luyện Speaking & nhóm nhỏ', TRUE, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.classrooms (id, name, location, capacity, description, is_active, created_at) OVERRIDING SYSTEM VALUE VALUES (4, 'Lab-301', 'Tầng 3 - Cơ sở chính', 25, 'Phòng Lab luyện nghe & thi thử máy tính', TRUE, '2026-12-05T15:10:32.774695Z');

-- Bảng: public.time_slots
INSERT INTO public.time_slots (id, name, start_time, end_time, description, is_active) OVERRIDING SYSTEM VALUE VALUES (1, 'Ca 1 (Sáng sớm)', '07:30:00', '09:30:00', 'Ca sáng 1', TRUE);
INSERT INTO public.time_slots (id, name, start_time, end_time, description, is_active) OVERRIDING SYSTEM VALUE VALUES (2, 'Ca 2 (Sáng muộn)', '09:45:00', '11:45:00', 'Ca sáng 2', TRUE);
INSERT INTO public.time_slots (id, name, start_time, end_time, description, is_active) OVERRIDING SYSTEM VALUE VALUES (3, 'Ca 3 (Đầu chiều)', '13:30:00', '15:30:00', 'Ca chiều 1', TRUE);
INSERT INTO public.time_slots (id, name, start_time, end_time, description, is_active) OVERRIDING SYSTEM VALUE VALUES (4, 'Ca 4 (Cuối chiều)', '15:45:00', '17:45:00', 'Ca chiều 2', TRUE);
INSERT INTO public.time_slots (id, name, start_time, end_time, description, is_active) OVERRIDING SYSTEM VALUE VALUES (5, 'Ca 5 (Tối)', '18:30:00', '20:30:00', 'Ca tối tiêu chuẩn', TRUE);

-- Bảng: public.vouchers
INSERT INTO public.vouchers (id, code, title, description, discount_type, discount_value, max_discount_amount, min_order_amount, is_public, usage_limit, used_count, valid_from, valid_until, is_active, created_at) OVERRIDING SYSTEM VALUE VALUES (1, 'WELCOME10', 'Chào mừng học viên mới - Giảm 10%', 'Giảm 10% tối đa 500.000 ₫ cho đơn từ 1.000.000 ₫.', 'percentage', 10, 500000, 1000000, TRUE, 100, 2, '2024-12-31T17:00:00.000000Z', '2027-06-30T16:59:59.000000Z', TRUE, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.vouchers (id, code, title, description, discount_type, discount_value, max_discount_amount, min_order_amount, is_public, usage_limit, used_count, valid_from, valid_until, is_active, created_at) OVERRIDING SYSTEM VALUE VALUES (2, 'SUMMER200K', 'Ưu đãi học phí - Giảm thẳng 200K', 'Giảm trực tiếp 200.000 ₫ cho hóa đơn từ 1.500.000 ₫.', 'fixed_amount', 200000, NULL, 1500000, TRUE, 50, 1, '2025-04-30T17:00:00.000000Z', '2027-03-31T16:59:59.000000Z', TRUE, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.vouchers (id, code, title, description, discount_type, discount_value, max_discount_amount, min_order_amount, is_public, usage_limit, used_count, valid_from, valid_until, is_active, created_at) OVERRIDING SYSTEM VALUE VALUES (3, 'VIP25', 'Tri ân học viên VIP - Giảm 25%', 'Voucher riêng tư cấp vào ví, giảm tối đa 1.000.000 ₫.', 'percentage', 25, 1000000, 2000000, FALSE, 30, 0, '2025-12-31T17:00:00.000000Z', '2027-03-31T16:59:59.000000Z', TRUE, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.vouchers (id, code, title, description, discount_type, discount_value, max_discount_amount, min_order_amount, is_public, usage_limit, used_count, valid_from, valid_until, is_active, created_at) OVERRIDING SYSTEM VALUE VALUES (4, 'NEWYEAR2027', 'Ưu đãi đầu năm 2027 - Giảm 15%', 'Chương trình sắp mở hiệu lực.', 'percentage', 15, 600000, 1200000, TRUE, 80, 0, '2026-12-31T17:00:00.000000Z', '2027-03-31T16:59:59.000000Z', TRUE, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.vouchers (id, code, title, description, discount_type, discount_value, max_discount_amount, min_order_amount, is_public, usage_limit, used_count, valid_from, valid_until, is_active, created_at) OVERRIDING SYSTEM VALUE VALUES (5, 'OLDDEAL30', 'Flash Sale năm 2025 - Giảm 30%', 'Voucher đã hết hạn để test bộ lọc.', 'percentage', 30, 800000, 1000000, TRUE, 40, 0, '2024-12-31T17:00:00.000000Z', '2025-12-31T16:59:59.000000Z', TRUE, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.vouchers (id, code, title, description, discount_type, discount_value, max_discount_amount, min_order_amount, is_public, usage_limit, used_count, valid_from, valid_until, is_active, created_at) OVERRIDING SYSTEM VALUE VALUES (6, 'DATA', 'voucher giua nam', NULL, 'percentage', 5, NULL, 0, TRUE, NULL, 0, '2026-12-07T05:51:00.000000Z', '2027-01-06T05:51:00.000000Z', TRUE, '2026-12-07T05:52:34.017744Z');

-- Bảng: public.teachers
INSERT INTO public.teachers (id, user_id, bio, qualification, is_verified, created_at, updated_at, salary) OVERRIDING SYSTEM VALUE VALUES (1, 2, '8 năm luyện thi IELTS học thuật, chuyên Writing & Speaking band 7.5+.', 'ThS. TESOL, IELTS 8.5', TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 8000000);
INSERT INTO public.teachers (id, user_id, bio, qualification, is_verified, created_at, updated_at, salary) OVERRIDING SYSTEM VALUE VALUES (2, 3, '6 năm giảng dạy IELTS Foundation và Giao tiếp phản xạ.', 'CELTA, IELTS 8.0', TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 6000000);
INSERT INTO public.teachers (id, user_id, bio, qualification, is_verified, created_at, updated_at, salary) OVERRIDING SYSTEM VALUE VALUES (3, 4, 'Chuyên gia luyện thi TOEIC 4 kỹ năng cho sinh viên và người đi làm.', 'TOEIC 990, Cử nhân Sư phạm Anh', TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 5000000);
INSERT INTO public.teachers (id, user_id, bio, qualification, is_verified, created_at, updated_at, salary) OVERRIDING SYSTEM VALUE VALUES (4, 5, 'Giảng viên Tiếng Anh Thương mại, thuyết trình và viết email công sở.', 'Cử nhân Ngôn ngữ Anh, IELTS 7.5', TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 3500000);
INSERT INTO public.teachers (id, user_id, bio, qualification, is_verified, created_at, updated_at, salary) OVERRIDING SYSTEM VALUE VALUES (5, 6, 'Giảng viên trẻ chuyên ngữ pháp nền tảng và phát âm IPA.', 'IELTS 7.5, Chứng chỉ Nghiệp vụ SP', FALSE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 2000000);

-- Bảng: public.courses
INSERT INTO public.courses (id, subject_id, title, description, thumbnail_url, level, price, is_published, created_at, updated_at, discount_percent) OVERRIDING SYSTEM VALUE VALUES (1, 1, 'IELTS Foundation 4.5 - 5.5', 'Xây dựng nền tảng từ vựng, ngữ pháp và 4 kỹ năng IELTS.', NULL, 'beginner', 4500000.00, TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 10);
INSERT INTO public.courses (id, subject_id, title, description, thumbnail_url, level, price, is_published, created_at, updated_at, discount_percent) OVERRIDING SYSTEM VALUE VALUES (2, 1, 'IELTS Intensive 6.5+', 'Chiến lược làm bài chuyên sâu Writing & Speaking 6.5+.', NULL, 'intermediate', 6500000.00, TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 15);
INSERT INTO public.courses (id, subject_id, title, description, thumbnail_url, level, price, is_published, created_at, updated_at, discount_percent) OVERRIDING SYSTEM VALUE VALUES (3, 1, 'IELTS Master 7.5+', 'Tối ưu tư duy học thuật và cấu trúc ghi điểm band cao.', NULL, 'advanced', 8000000.00, TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 0);
INSERT INTO public.courses (id, subject_id, title, description, thumbnail_url, level, price, is_published, created_at, updated_at, discount_percent) OVERRIDING SYSTEM VALUE VALUES (4, 2, 'TOEIC 650+ Cấp tốc', 'Hệ thống từ vựng và luyện đề Listening - Reading sát đề ETS.', NULL, 'intermediate', 3800000.00, TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 20);
INSERT INTO public.courses (id, subject_id, title, description, thumbnail_url, level, price, is_published, created_at, updated_at, discount_percent) OVERRIDING SYSTEM VALUE VALUES (5, 3, 'Giao tiếp Phản xạ Cơ bản', 'Chuẩn hóa phát âm IPA và giao tiếp chủ đề đời sống.', NULL, 'beginner', 3200000.00, TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 10);
INSERT INTO public.courses (id, subject_id, title, description, thumbnail_url, level, price, is_published, created_at, updated_at, discount_percent) OVERRIDING SYSTEM VALUE VALUES (6, 4, 'Business English Pro', 'Viết email, thuyết trình và đàm phán tiếng Anh công sở.', NULL, 'advanced', 5200000.00, TRUE, '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z', 0);

-- Bảng: public.course_classes
INSERT INTO public.course_classes (id, course_id, class_code, class_name, start_date, end_date, max_students, price, status, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (1, 1, 'IELTS-F01', 'IELTS Foundation K01', '2026-10-01', '2027-01-15', 20, 4500000.00, 'ongoing', '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.course_classes (id, course_id, class_code, class_name, start_date, end_date, max_students, price, status, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (2, 2, 'IELTS-I02', 'IELTS Intensive 6.5+ K02', '2026-10-15', '2027-02-15', 18, 6500000.00, 'ongoing', '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.course_classes (id, course_id, class_code, class_name, start_date, end_date, max_students, price, status, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (3, 4, 'TOEIC-650A', 'TOEIC 650+ Tối T3-5-7', '2026-11-01', '2027-02-28', 24, 3800000.00, 'ongoing', '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.course_classes (id, course_id, class_code, class_name, start_date, end_date, max_students, price, status, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (4, 5, 'COMM-B01', 'Giao tiếp Cơ bản Sáng', '2026-12-20', '2027-03-20', 20, 3200000.00, 'ongoing', '2026-12-05T15:10:32.774695Z', '2026-12-20T07:20:10.166356Z');
INSERT INTO public.course_classes (id, course_id, class_code, class_name, start_date, end_date, max_students, price, status, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (5, 6, 'BIZ-P01', 'Business English Cuối tuần', '2026-12-25', '2027-03-30', 18, 5200000.00, 'ongoing', '2026-12-05T15:10:32.774695Z', '2026-12-24T19:15:50.440195Z');
INSERT INTO public.course_classes (id, course_id, class_code, class_name, start_date, end_date, max_students, price, status, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (6, 3, 'IELTS-M01', 'IELTS Master 7.5+ (Đã xong)', '2025-08-01', '2025-11-30', 15, 8000000.00, 'completed', '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');

-- Bảng: public.user_vouchers
INSERT INTO public.user_vouchers (id, user_id, voucher_id, assigned_at, expires_at, is_used, used_at) OVERRIDING SYSTEM VALUE VALUES (1, 7, 1, '2026-02-10T02:00:00.000000Z', '2027-06-30T16:59:59.000000Z', TRUE, '2026-02-10T03:00:00.000000Z');
INSERT INTO public.user_vouchers (id, user_id, voucher_id, assigned_at, expires_at, is_used, used_at) OVERRIDING SYSTEM VALUE VALUES (2, 8, 1, '2026-05-12T02:00:00.000000Z', '2027-06-30T16:59:59.000000Z', TRUE, '2026-05-12T03:00:00.000000Z');
INSERT INTO public.user_vouchers (id, user_id, voucher_id, assigned_at, expires_at, is_used, used_at) OVERRIDING SYSTEM VALUE VALUES (3, 9, 2, '2026-08-18T02:00:00.000000Z', '2027-03-31T16:59:59.000000Z', TRUE, '2026-08-18T03:00:00.000000Z');
INSERT INTO public.user_vouchers (id, user_id, voucher_id, assigned_at, expires_at, is_used, used_at) OVERRIDING SYSTEM VALUE VALUES (4, 7, 3, '2026-11-01T02:00:00.000000Z', '2027-03-31T16:59:59.000000Z', FALSE, NULL);
INSERT INTO public.user_vouchers (id, user_id, voucher_id, assigned_at, expires_at, is_used, used_at) OVERRIDING SYSTEM VALUE VALUES (5, 8, 3, '2026-11-01T02:00:00.000000Z', '2027-03-31T16:59:59.000000Z', FALSE, NULL);
INSERT INTO public.user_vouchers (id, user_id, voucher_id, assigned_at, expires_at, is_used, used_at) OVERRIDING SYSTEM VALUE VALUES (6, 9, 3, '2026-11-01T02:00:00.000000Z', '2027-03-31T16:59:59.000000Z', FALSE, NULL);
INSERT INTO public.user_vouchers (id, user_id, voucher_id, assigned_at, expires_at, is_used, used_at) OVERRIDING SYSTEM VALUE VALUES (7, 10, 3, '2026-11-01T02:00:00.000000Z', '2027-03-31T16:59:59.000000Z', FALSE, NULL);
INSERT INTO public.user_vouchers (id, user_id, voucher_id, assigned_at, expires_at, is_used, used_at) OVERRIDING SYSTEM VALUE VALUES (8, 11, 3, '2026-11-01T02:00:00.000000Z', '2027-03-31T16:59:59.000000Z', FALSE, NULL);
INSERT INTO public.user_vouchers (id, user_id, voucher_id, assigned_at, expires_at, is_used, used_at) OVERRIDING SYSTEM VALUE VALUES (9, 7, 2, '2026-12-06T16:14:36.510492Z', '2027-03-31T23:59:59.000000Z', FALSE, NULL);

-- Bảng: public.lessons
INSERT INTO public.lessons (id, course_id, title, order_index, content_type, content, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (1, 1, 'Pronunciation & Basic Sentence Structures', 1, 'grammar', 'Ôn tập cấu trúc câu đơn, câu ghép và phát âm chuẩn.', '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.lessons (id, course_id, title, order_index, content_type, content, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (2, 1, 'IELTS Listening Part 1 & 2 Strategies', 2, 'listening', 'Kỹ năng bắt từ khóa và điền biểu mẫu.', '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.lessons (id, course_id, title, order_index, content_type, content, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (3, 2, 'IELTS Writing Task 1: Charts & Trends', 1, 'writing', 'Cách mô tả biểu đồ đường, cột và so sánh số liệu.', '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.lessons (id, course_id, title, order_index, content_type, content, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (4, 2, 'IELTS Speaking Part 2 Cue Card Mastery', 2, 'speaking', 'Triển khai ý mạch lạc trong 2 phút nói liên tục.', '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.lessons (id, course_id, title, order_index, content_type, content, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (5, 4, 'TOEIC Part 5: Word Forms & Tenses', 1, 'grammar', 'Mẹo xử lý nhanh câu hỏi từ loại và thì.', '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.lessons (id, course_id, title, order_index, content_type, content, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (6, 5, 'Daily Conversations & IPA Sounds', 1, 'speaking', 'Luyện 44 âm IPA và hội thoại tình huống.', '2026-12-05T15:10:32.774695Z', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.lessons (id, course_id, title, order_index, content_type, content, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (7, 2, 'rety gyhjhgjfgghjjghdgyhi', 2, 'vocabulary', 'EL_LESSON_MEDIA_V1
{"Text":"ghjkolgfioufo","Video":null,"Pdf":null}', '2026-12-05T15:45:25.409130Z', '2026-12-05T15:45:25.455859Z');
INSERT INTO public.lessons (id, course_id, title, order_index, content_type, content, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (8, 4, 'hihi', 1, 'vocabulary', 'EL_LESSON_MEDIA_V1
{"Text":"hihi","Video":null,"Pdf":null}', '2026-12-06T07:55:55.209501Z', '2026-12-06T07:55:55.227409Z');

-- Bảng: public.questions
INSERT INTO public.questions (id, lesson_id, question_text, audio_url, question_type, default_points, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (1, 5, '11111', NULL, 'essay', 1, '2026-12-06T08:42:24.357297Z', '2026-12-06T08:42:24.363466Z');
INSERT INTO public.questions (id, lesson_id, question_text, audio_url, question_type, default_points, created_at, updated_at) OVERRIDING SYSTEM VALUE VALUES (2, 5, '222', NULL, 'essay', 1, '2026-12-06T08:42:35.805513Z', '2026-12-06T08:42:35.807998Z');

-- Bảng: public.exams
INSERT INTO public.exams (id, course_id, created_by_teacher_id, title, description, duration_minutes, pass_score, max_attempts, is_published, created_at, updated_at, review_status) OVERRIDING SYSTEM VALUE VALUES (1, 2, 1, 'Online 1 - S01', NULL, 45, 5, NULL, FALSE, '2026-12-05T15:50:00.000000Z', '2026-12-05T17:50:00.000000Z', NULL);
INSERT INTO public.exams (id, course_id, created_by_teacher_id, title, description, duration_minutes, pass_score, max_attempts, is_published, created_at, updated_at, review_status) OVERRIDING SYSTEM VALUE VALUES (2, 4, 3, 'Huhuhu', NULL, 45, 5, NULL, FALSE, '2026-12-06T08:40:00.000000Z', '2026-12-06T10:40:00.000000Z', NULL);

-- Bảng: public.class_teachers
INSERT INTO public.class_teachers (id, class_id, teacher_id, role, assigned_at) OVERRIDING SYSTEM VALUE VALUES (1, 1, 2, 'main', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_teachers (id, class_id, teacher_id, role, assigned_at) OVERRIDING SYSTEM VALUE VALUES (2, 2, 1, 'main', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_teachers (id, class_id, teacher_id, role, assigned_at) OVERRIDING SYSTEM VALUE VALUES (3, 3, 3, 'main', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_teachers (id, class_id, teacher_id, role, assigned_at) OVERRIDING SYSTEM VALUE VALUES (4, 4, 5, 'main', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_teachers (id, class_id, teacher_id, role, assigned_at) OVERRIDING SYSTEM VALUE VALUES (5, 5, 4, 'main', '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_teachers (id, class_id, teacher_id, role, assigned_at) OVERRIDING SYSTEM VALUE VALUES (6, 6, 1, 'main', '2026-12-05T15:10:32.774695Z');

-- Bảng: public.class_schedules
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (1, 1, 1, 5, 2, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (2, 1, 1, 5, 4, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (3, 1, 1, 5, 6, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (4, 2, 3, 5, 2, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (5, 2, 3, 5, 4, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (6, 2, 3, 5, 6, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (7, 3, 2, 5, 3, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (8, 3, 2, 5, 5, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (9, 3, 2, 5, 7, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (10, 4, 1, 1, 2, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (11, 4, 1, 1, 4, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (12, 4, 1, 1, 6, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (13, 5, 3, 2, 7, '2026-12-05T15:10:32.774695Z');
INSERT INTO public.class_schedules (id, class_id, classroom_id, time_slot_id, day_of_week, created_at) OVERRIDING SYSTEM VALUE VALUES (14, 5, 3, 2, 1, '2026-12-05T15:10:32.774695Z');

-- Bảng: public.class_lessons
INSERT INTO public.class_lessons (id, class_id, lesson_id, schedule_id, teacher_id, schedule_date, status, notes, created_at, order_index) OVERRIDING SYSTEM VALUE VALUES (1, 2, 7, NULL, NULL, NULL, 'scheduled', NULL, '2026-12-05T15:45:26.431716Z', 2);
INSERT INTO public.class_lessons (id, class_id, lesson_id, schedule_id, teacher_id, schedule_date, status, notes, created_at, order_index) OVERRIDING SYSTEM VALUE VALUES (2, 2, 3, NULL, NULL, NULL, 'scheduled', NULL, '2026-12-05T16:16:18.820297Z', 3);
INSERT INTO public.class_lessons (id, class_id, lesson_id, schedule_id, teacher_id, schedule_date, status, notes, created_at, order_index) OVERRIDING SYSTEM VALUE VALUES (3, 2, 4, NULL, NULL, NULL, 'scheduled', NULL, '2026-12-05T16:16:39.760062Z', 4);
INSERT INTO public.class_lessons (id, class_id, lesson_id, schedule_id, teacher_id, schedule_date, status, notes, created_at, order_index) OVERRIDING SYSTEM VALUE VALUES (4, 3, 8, NULL, NULL, NULL, 'scheduled', NULL, '2026-12-06T07:55:56.430201Z', 1);

-- Bảng: public.enrollments
INSERT INTO public.enrollments (id, user_id, class_id, enrolled_at, status) OVERRIDING SYSTEM VALUE VALUES (1, 7, 6, '2025-08-05T03:00:00.000000Z', 'completed');
INSERT INTO public.enrollments (id, user_id, class_id, enrolled_at, status) OVERRIDING SYSTEM VALUE VALUES (2, 8, 6, '2025-09-10T07:00:00.000000Z', 'completed');
INSERT INTO public.enrollments (id, user_id, class_id, enrolled_at, status) OVERRIDING SYSTEM VALUE VALUES (3, 7, 1, '2026-02-10T03:00:00.000000Z', 'active');
INSERT INTO public.enrollments (id, user_id, class_id, enrolled_at, status) OVERRIDING SYSTEM VALUE VALUES (4, 8, 2, '2026-05-12T03:00:00.000000Z', 'active');
INSERT INTO public.enrollments (id, user_id, class_id, enrolled_at, status) OVERRIDING SYSTEM VALUE VALUES (5, 9, 3, '2026-08-18T03:00:00.000000Z', 'active');
INSERT INTO public.enrollments (id, user_id, class_id, enrolled_at, status) OVERRIDING SYSTEM VALUE VALUES (6, 10, 1, '2026-10-05T04:00:00.000000Z', 'active');
INSERT INTO public.enrollments (id, user_id, class_id, enrolled_at, status) OVERRIDING SYSTEM VALUE VALUES (7, 11, 2, '2026-11-12T08:00:00.000000Z', 'active');
INSERT INTO public.enrollments (id, user_id, class_id, enrolled_at, status) OVERRIDING SYSTEM VALUE VALUES (8, 9, 4, '2026-12-01T02:30:00.000000Z', 'active');
INSERT INTO public.enrollments (id, user_id, class_id, enrolled_at, status) OVERRIDING SYSTEM VALUE VALUES (9, 10, 5, '2026-12-03T09:00:00.000000Z', 'active');
INSERT INTO public.enrollments (id, user_id, class_id, enrolled_at, status) OVERRIDING SYSTEM VALUE VALUES (10, 7, 3, '2026-12-07T02:33:19.532665Z', 'active');

-- Bảng: public.payments
INSERT INTO public.payments (id, user_id, class_id, enrollment_id, transaction_code, amount, payment_method, status, paid_at, note, created_at, updated_at, original_amount, course_discount_amount, voucher_discount_amount, user_voucher_id) OVERRIDING SYSTEM VALUE VALUES (1, 7, 6, 1, 'TX-20250805-001', 8000000, 'bank_transfer', 'completed', '2025-08-05T03:05:00.000000Z', '[INV:HD-20250805-001] Học phí IELTS Master 7.5+', '2025-08-05T03:00:00.000000Z', '2026-12-05T15:10:32.774695Z', 8000000, 0, 0, NULL);
INSERT INTO public.payments (id, user_id, class_id, enrollment_id, transaction_code, amount, payment_method, status, paid_at, note, created_at, updated_at, original_amount, course_discount_amount, voucher_discount_amount, user_voucher_id) OVERRIDING SYSTEM VALUE VALUES (2, 8, 6, 2, 'TX-20250910-002', 8000000, 'cash', 'completed', '2025-09-10T07:10:00.000000Z', '[INV:HD-20250910-002] Học phí IELTS Master 7.5+', '2025-09-10T07:00:00.000000Z', '2026-12-05T15:10:32.774695Z', 8000000, 0, 0, NULL);
INSERT INTO public.payments (id, user_id, class_id, enrollment_id, transaction_code, amount, payment_method, status, paid_at, note, created_at, updated_at, original_amount, course_discount_amount, voucher_discount_amount, user_voucher_id) OVERRIDING SYSTEM VALUE VALUES (3, 7, 1, 3, 'TX-20260210-003', 3645000, 'bank_transfer', 'completed', '2026-02-10T03:05:00.000000Z', '[INV:HD-20260210-003] Áp giảm môn 10% + WELCOME10', '2026-02-10T03:00:00.000000Z', '2026-12-05T15:10:32.774695Z', 4500000, 450000, 405000, 1);
INSERT INTO public.payments (id, user_id, class_id, enrollment_id, transaction_code, amount, payment_method, status, paid_at, note, created_at, updated_at, original_amount, course_discount_amount, voucher_discount_amount, user_voucher_id) OVERRIDING SYSTEM VALUE VALUES (4, 8, 2, 4, 'TX-20260512-004', 5025000, 'bank_transfer', 'completed', '2026-05-12T03:05:00.000000Z', '[INV:HD-20260512-004] Áp giảm môn 15% + WELCOME10', '2026-05-12T03:00:00.000000Z', '2026-12-05T15:10:32.774695Z', 6500000, 975000, 500000, 2);
INSERT INTO public.payments (id, user_id, class_id, enrollment_id, transaction_code, amount, payment_method, status, paid_at, note, created_at, updated_at, original_amount, course_discount_amount, voucher_discount_amount, user_voucher_id) OVERRIDING SYSTEM VALUE VALUES (5, 9, 3, 5, 'TX-20260818-005', 2840000, 'cash', 'completed', '2026-08-18T03:05:00.000000Z', '[INV:HD-20260818-005] Áp giảm môn 20% + SUMMER200K', '2026-08-18T03:00:00.000000Z', '2026-12-05T15:10:32.774695Z', 3800000, 760000, 200000, 3);
INSERT INTO public.payments (id, user_id, class_id, enrollment_id, transaction_code, amount, payment_method, status, paid_at, note, created_at, updated_at, original_amount, course_discount_amount, voucher_discount_amount, user_voucher_id) OVERRIDING SYSTEM VALUE VALUES (6, 10, 1, 6, 'TX-20261005-006', 4050000, 'bank_transfer', 'completed', '2026-10-05T04:05:00.000000Z', '[INV:HD-20261005-006] Học phí IELTS Foundation', '2026-10-05T04:00:00.000000Z', '2026-12-05T15:10:32.774695Z', 4500000, 450000, 0, NULL);
INSERT INTO public.payments (id, user_id, class_id, enrollment_id, transaction_code, amount, payment_method, status, paid_at, note, created_at, updated_at, original_amount, course_discount_amount, voucher_discount_amount, user_voucher_id) OVERRIDING SYSTEM VALUE VALUES (7, 11, 2, 7, 'TX-20261112-007', 5525000, 'cash', 'completed', '2026-11-12T08:05:00.000000Z', '[INV:HD-20261112-007] Học phí IELTS Intensive', '2026-11-12T08:00:00.000000Z', '2026-12-05T15:10:32.774695Z', 6500000, 975000, 0, NULL);
INSERT INTO public.payments (id, user_id, class_id, enrollment_id, transaction_code, amount, payment_method, status, paid_at, note, created_at, updated_at, original_amount, course_discount_amount, voucher_discount_amount, user_voucher_id) OVERRIDING SYSTEM VALUE VALUES (8, 9, 4, 8, 'TX-20261201-008', 2880000, 'bank_transfer', 'completed', '2026-12-01T02:35:00.000000Z', '[INV:HD-20261201-008] Học phí Giao tiếp Cơ bản', '2026-12-01T02:30:00.000000Z', '2026-12-05T15:10:32.774695Z', 3200000, 320000, 0, NULL);
INSERT INTO public.payments (id, user_id, class_id, enrollment_id, transaction_code, amount, payment_method, status, paid_at, note, created_at, updated_at, original_amount, course_discount_amount, voucher_discount_amount, user_voucher_id) OVERRIDING SYSTEM VALUE VALUES (9, 10, 5, 9, 'TX-20261203-009', 5200000, 'bank_transfer', 'pending', NULL, '[INV:HD-20261203-009] Chờ xác nhận chuyển khoản', '2026-12-03T09:00:00.000000Z', '2026-12-05T15:10:32.774695Z', 5200000, 0, 0, NULL);
INSERT INTO public.payments (id, user_id, class_id, enrollment_id, transaction_code, amount, payment_method, status, paid_at, note, created_at, updated_at, original_amount, course_discount_amount, voucher_discount_amount, user_voucher_id) OVERRIDING SYSTEM VALUE VALUES (10, 7, 3, 10, 'PAY-20261207023320-0007-0003', 3040000.00, 'bank_transfer', 'completed', '2026-12-07T02:33:20.211064Z', 'Thanh toán học phí lớp TOEIC 650+ Tối T3-5-7 (TOEIC-650A)', '2026-12-07T02:33:20.211143Z', '2026-12-07T02:33:20.211172Z', 3800000.00, 760000, 0, NULL);

-- Bảng: public.course_reviews
INSERT INTO public.course_reviews (id, user_id, course_id, rating, comment, created_at) OVERRIDING SYSTEM VALUE VALUES (1, 7, 3, 5, 'Thầy Khoa sửa bài Writing rất chi tiết, mình tăng từ 6.0 lên 7.5.', '2025-12-05T12:00:00.000000Z');
INSERT INTO public.course_reviews (id, user_id, course_id, rating, comment, created_at) OVERRIDING SYSTEM VALUE VALUES (2, 8, 3, 5, 'Lộ trình học rõ ràng, tài liệu sát đề thi thật.', '2025-12-08T13:00:00.000000Z');
INSERT INTO public.course_reviews (id, user_id, course_id, rating, comment, created_at) OVERRIDING SYSTEM VALUE VALUES (3, 7, 1, 4, 'Cô Hà giảng dễ hiểu, lớp học sôi nổi.', '2026-03-15T11:30:00.000000Z');
INSERT INTO public.course_reviews (id, user_id, course_id, rating, comment, created_at) OVERRIDING SYSTEM VALUE VALUES (4, 9, 4, 5, 'Thầy Bảo chỉ nhiều mẹo làm TOEIC cực nhanh.', '2026-09-20T14:00:00.000000Z');

-- Bảng: public.exam_questions
-- (0 dòng)

-- Bảng: public.flashcards
INSERT INTO public.flashcards (id, user_id, word, meaning, phonetic, audio_url, example_sentence, next_review_at, interval_days, created_at) OVERRIDING SYSTEM VALUE VALUES (1, 7, 'Strategy', 'Chiến lược', 'abc', NULL, 'Our marketing strategy focus on digital channel', '2026-12-07T00:51:33.546391Z', 1, '2026-12-07T00:51:33.546391Z');

-- Bảng: public.question_answers
-- (0 dòng)

-- Bảng: public.question_options
-- (0 dòng)

-- Bảng: public.user_exams
-- (0 dòng)

-- Bảng: public.user_exam_answers
-- (0 dòng)

-- Bảng: public.grade_changes
-- (0 dòng)

-- Bảng: public.user_progress
-- (0 dòng)

-- =====================================================================
-- 5. ĐỒNG BỘ LẠI SEQUENCE / IDENTITY CHO MỌI BẢNG CÓ CỘT IDENTITY ID
-- =====================================================================
SELECT setval(pg_get_serial_sequence('public.users', 'id'), COALESCE((SELECT MAX(id) FROM public.users), 1), (SELECT COUNT(*) > 0 FROM public.users));
SELECT setval(pg_get_serial_sequence('public.subjects', 'id'), COALESCE((SELECT MAX(id) FROM public.subjects), 1), (SELECT COUNT(*) > 0 FROM public.subjects));
SELECT setval(pg_get_serial_sequence('public.classrooms', 'id'), COALESCE((SELECT MAX(id) FROM public.classrooms), 1), (SELECT COUNT(*) > 0 FROM public.classrooms));
SELECT setval(pg_get_serial_sequence('public.time_slots', 'id'), COALESCE((SELECT MAX(id) FROM public.time_slots), 1), (SELECT COUNT(*) > 0 FROM public.time_slots));
SELECT setval(pg_get_serial_sequence('public.vouchers', 'id'), COALESCE((SELECT MAX(id) FROM public.vouchers), 1), (SELECT COUNT(*) > 0 FROM public.vouchers));
SELECT setval(pg_get_serial_sequence('public.teachers', 'id'), COALESCE((SELECT MAX(id) FROM public.teachers), 1), (SELECT COUNT(*) > 0 FROM public.teachers));
SELECT setval(pg_get_serial_sequence('public.courses', 'id'), COALESCE((SELECT MAX(id) FROM public.courses), 1), (SELECT COUNT(*) > 0 FROM public.courses));
SELECT setval(pg_get_serial_sequence('public.course_classes', 'id'), COALESCE((SELECT MAX(id) FROM public.course_classes), 1), (SELECT COUNT(*) > 0 FROM public.course_classes));
SELECT setval(pg_get_serial_sequence('public.user_vouchers', 'id'), COALESCE((SELECT MAX(id) FROM public.user_vouchers), 1), (SELECT COUNT(*) > 0 FROM public.user_vouchers));
SELECT setval(pg_get_serial_sequence('public.lessons', 'id'), COALESCE((SELECT MAX(id) FROM public.lessons), 1), (SELECT COUNT(*) > 0 FROM public.lessons));
SELECT setval(pg_get_serial_sequence('public.questions', 'id'), COALESCE((SELECT MAX(id) FROM public.questions), 1), (SELECT COUNT(*) > 0 FROM public.questions));
SELECT setval(pg_get_serial_sequence('public.exams', 'id'), COALESCE((SELECT MAX(id) FROM public.exams), 1), (SELECT COUNT(*) > 0 FROM public.exams));
SELECT setval(pg_get_serial_sequence('public.class_teachers', 'id'), COALESCE((SELECT MAX(id) FROM public.class_teachers), 1), (SELECT COUNT(*) > 0 FROM public.class_teachers));
SELECT setval(pg_get_serial_sequence('public.class_schedules', 'id'), COALESCE((SELECT MAX(id) FROM public.class_schedules), 1), (SELECT COUNT(*) > 0 FROM public.class_schedules));
SELECT setval(pg_get_serial_sequence('public.class_lessons', 'id'), COALESCE((SELECT MAX(id) FROM public.class_lessons), 1), (SELECT COUNT(*) > 0 FROM public.class_lessons));
SELECT setval(pg_get_serial_sequence('public.enrollments', 'id'), COALESCE((SELECT MAX(id) FROM public.enrollments), 1), (SELECT COUNT(*) > 0 FROM public.enrollments));
SELECT setval(pg_get_serial_sequence('public.payments', 'id'), COALESCE((SELECT MAX(id) FROM public.payments), 1), (SELECT COUNT(*) > 0 FROM public.payments));
SELECT setval(pg_get_serial_sequence('public.course_reviews', 'id'), COALESCE((SELECT MAX(id) FROM public.course_reviews), 1), (SELECT COUNT(*) > 0 FROM public.course_reviews));
SELECT setval(pg_get_serial_sequence('public.exam_questions', 'id'), COALESCE((SELECT MAX(id) FROM public.exam_questions), 1), (SELECT COUNT(*) > 0 FROM public.exam_questions));
SELECT setval(pg_get_serial_sequence('public.flashcards', 'id'), COALESCE((SELECT MAX(id) FROM public.flashcards), 1), (SELECT COUNT(*) > 0 FROM public.flashcards));
SELECT setval(pg_get_serial_sequence('public.question_answers', 'id'), COALESCE((SELECT MAX(id) FROM public.question_answers), 1), (SELECT COUNT(*) > 0 FROM public.question_answers));
SELECT setval(pg_get_serial_sequence('public.question_options', 'id'), COALESCE((SELECT MAX(id) FROM public.question_options), 1), (SELECT COUNT(*) > 0 FROM public.question_options));
SELECT setval(pg_get_serial_sequence('public.user_exams', 'id'), COALESCE((SELECT MAX(id) FROM public.user_exams), 1), (SELECT COUNT(*) > 0 FROM public.user_exams));
SELECT setval(pg_get_serial_sequence('public.user_exam_answers', 'id'), COALESCE((SELECT MAX(id) FROM public.user_exam_answers), 1), (SELECT COUNT(*) > 0 FROM public.user_exam_answers));
SELECT setval(pg_get_serial_sequence('public.grade_changes', 'id'), COALESCE((SELECT MAX(id) FROM public.grade_changes), 1), (SELECT COUNT(*) > 0 FROM public.grade_changes));
SELECT setval(pg_get_serial_sequence('public.user_progress', 'id'), COALESCE((SELECT MAX(id) FROM public.user_progress), 1), (SELECT COUNT(*) > 0 FROM public.user_progress));

COMMIT;
