using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace tcp_to_udp
{
    //================ Мембранный принтер: команды шлюза, плата 2, калибровка высот сопел ================
    // Команды пульта (main …):
    //   M650 <маска>     — какие головки печатают (бит 0 — головка 1); M620 <0..5> — то же для одной
    //   M621             — все Z в парковку;  M622 <0..5> — Z одной головки в парковку
    //   M631 <n>         — калибровка высоты сопла головки n (1..6) лазером; 0 — всех выбранных по очереди
    //   M651 <n> <dz>    — задать поправку Z головки n вручную, мм (относительно опорной — обычно головки 1)
    //   M652             — прислать поправки строкой «off dz1 … dz6 <маска откалиброванных> t1 … t6 <маска измеренных>»
    //   M656 <n> [мм|X]  — расстояние «луч → стол» головки n: без числа — запомнить по текущей Z (сопло на столе),
    //                      с числом — задать, X — забыть
    //   M700             — стоп: программа, калибровка, обе платы
    //   M623             — базирование обеих плат (все Z, затем X, Y и стол)
    //   M624 <0..5>      — захват шприца головки: каретка поршня едет до концевика штока, серво зажимает (делает плата)
    //   M625 <0..5> <v>  — серво головки: 1 — зажать, 0 — открыть (положения servo_close_pos / servo_open_pos);
    //                      головка -1 — все шесть. Серво двигаются по одному с паузой servo_gap_ms
    //   M626 [0..5]      — базирование каретки поршня головки (без номера — всех выбранных)
    //   M653 <мм> | W | A — стол (оба мотора платы 2 вместе): в положение, мм; W — рабочее, A — убрать
    //   M654             — базирование стола (оба мотора, каждый до своего концевика)
    //   M655 <1|0>       — прижим поворотного стола: 1 — прижать, 0 — отпустить (серво 3 и 4 платы 2, по одному)
    // Плата 1 (num1, «R»): 192.168.10.212:52000 — X, Y, головки 4–6, лазер.
    // Плата 2 (num2, «L»): 192.168.10.211:52100 — стол, головки 1–3; ответы — на порт 50001 этого ПК.
    partial class Udp_to_tcp
    {
        string ip2 = "192.168.10.211";
        int port_udp2 = 52100;
        int port_local2 = 50001;

        long board2_last_rx = 0;                      // DateTime.Ticks последней телеметрии платы 2
        const long BOARD2_TIMEOUT_TICKS = 2 * TimeSpan.TicksPerSecond;

        int[] home_stage_prev = new int[3];
        // Home по одному мотору (M587 I<z> H): плата 2 со старой прошивкой не понимает M589 X K Q и после Z
        // базировала бы стол, поэтому пульт ищет ноль Z её головок по одному. Стадии базирования при этом нет —
        // конец Home шлюз узнаёт по тому, что моторы платы поехали, а потом остановились.
        bool[] home_direct_pending = new bool[3];
        bool[] home_direct_seen_move = new bool[3];
        long[] home_direct_t = new long[3];

        // команда плате board от пульта: поиск нуля мотора Z головки?
        void note_home_cmd(int board, string body)
        {
            if (!body.StartsWith("M587") || body.IndexOf(" H", StringComparison.Ordinal) < 0) return;
            int motor = -1;
            foreach (var t in body.Split(' '))
                if (t.Length > 1 && t[0] == 'I') int.TryParse(t.Substring(1), out motor);
            for (int h = 0; h < StepperPrinter.HEADS; h++)
                if (StepperPrinter.head_board(h) == board && printer.z_motor(h) == motor)
                {
                    if (!home_direct_pending[board]) Console.WriteLine("Плата " + board + ": Home Z головок по одному");
                    home_direct_pending[board] = true;
                    home_direct_seen_move[board] = false;
                    home_direct_t[board] = DateTime.Now.Ticks;
                    return;
                }
        }

        // калибровка высот сопел
        List<int> calib_queue = new List<int>();
        int calib_stage = 0;
        int calib_head = 0;
        int calib_restore_mask = 0;
        bool calib_hit_seen = false;
        long calib_t = 0;
        const long CALIB_STAGE_TIMEOUT_TICKS = 180 * TimeSpan.TicksPerSecond;

        static string inv(double v) { return Math.Round(v, 4).ToString(CultureInfo.InvariantCulture); }

        //---------------- плата 2 ----------------
        void board2_seen()
        {
            board2_last_rx = DateTime.Now.Ticks;
            if (!printer.board2_active)
            {
                printer.board2_active = true;
                Console.WriteLine("Плата 2 на связи");
                if (printer.settins_string != null) send_board2_settings();
            }
        }

        void board2_check()
        {
            if (printer.board2_active && DateTime.Now.Ticks - board2_last_rx > BOARD2_TIMEOUT_TICKS)
            {
                printer.board2_active = false;
                commands2.Clear();                    // иначе очередь не опустеет и шлюз встанет
                initing2 = false;
                Console.WriteLine("Плата 2 не отвечает — работаю без неё (головки 1–3 и стол недоступны)");
            }
        }

        void send_board2_settings()
        {
            var st = printer.settins_string;
            if (st == null || !printer.board2_active) return;   // отправится, когда плата 2 выйдет на связь
            for (int i = 0; i < st.motors_count2; i++)
            {
                load_commands(new[] { "num2 M587" +
                    " I" + i +
                    " A" + Math.Round(st.a_max2[i], 3).ToString(CultureInfo.InvariantCulture) +
                    " V" + Math.Round(st.v_def2[i], 3).ToString(CultureInfo.InvariantCulture) +
                    " E" + st.end_inv2[i] +
                    " D" + st.motor_dir2[i] +
                    " R" + st.steps_per_mm2[i] +
                    " K" + st.home_dir2[i] });
                load_commands(new[] { "num2 M587 I" + i + " X" + st.soft_min_pos2[i] + " Y" + st.soft_max_pos2[i] +
                    " Z" + (i < st.soft_en2.Length && st.soft_en2[i] != 0 ? 1 : 0) });
            }
            load_commands(new[] { "num2 M588 K" + printer.z_mask_of(2, printer.print_mask) + " L" + printer.e_mask_of(2, printer.print_mask) });
            foreach (var c in servo_setting_commands(2)) load_commands(new[] { c });
            foreach (var c in motor_current_commands(2)) load_commands(new[] { c });
            load_commands(new[] { "num2 M589 J" + (st.syr_end_trig_level != 0 ? 1 : 0) });
        }

        // ток драйверов TMC2209 (M906, мА RMS) по motor_current1/2: буквы осей прошивки для моторов 0..7 —
        // X Y Z A B C U E (Octopus: M0..M7). 0 — не трогать
        static readonly string[] MOTOR_AXIS = { "X", "Y", "Z", "A", "B", "C", "U", "E" };
        List<string> motor_current_commands(int board)
        {
            var res = new List<string>();
            var st = printer.settins_string;
            var cur = st == null ? null : (board == 1 ? st.motor_current1 : st.motor_current2);
            if (cur == null) return res;
            var parts = new List<string>();
            for (int i = 0; i < 8 && i < cur.Length; i++)
                if (cur[i] > 0) parts.Add(MOTOR_AXIS[i] + cur[i]);
            if (parts.Count > 0) res.Add("num" + board + " M906 " + string.Join(" ", parts));
            return res;
        }

        // положения серво захвата (закрыто/открыто) для головок платы board: M587 I<серво> U<закр> O<откр>
        List<string> servo_setting_commands(int board)
        {
            var st = printer.settins_string!;
            var res = new List<string>();
            for (int h = 0; h < StepperPrinter.HEADS; h++)
            {
                if (StepperPrinter.head_board(h) != board) continue;
                res.Add("num" + board + " M587 I" + StepperPrinter.head_servo(h) + " U" + st.servo_close_pos[h] + " O" + st.servo_open_pos[h]);
            }
            if (board == 2)   // серво прижима стола — серво 3 и 4 платы 2
                for (int k = 0; k < 2; k++)
                    res.Add("num2 M587 I" + (3 + k) + " U" + st.table_clamp_close_pos[k] + " O" + st.table_clamp_open_pos[k]);
            return res;
        }

        // плата 1 — при загрузке настроек (плата 2 — в send_board2_settings, когда выйдет на связь)
        void send_servo_settings()
        {
            foreach (var c in servo_setting_commands(1)) _TCPserver1.pushBuffer_in(c + "\n");
        }

        //---------------- сервоприводы по одному ----------------
        // SG90 при старте тянут заметный ток: команды серво уходят с паузой servo_gap_ms
        readonly Queue<string> servo_queue = new Queue<string>();
        long servo_next_ticks = 0;

        void queue_servo(int h, bool close)
        {
            var b = StepperPrinter.head_board(h);
            if (b == 2 && !printer.board2_active) { Console.WriteLine("Серво головки " + (h + 1) + ": плата 2 не на связи"); return; }
            servo_queue.Enqueue("num" + b + " M577 I" + StepperPrinter.head_servo(h) + (close ? " U" : " O"));
        }

        void servo_queue_step()
        {
            if (servo_queue.Count == 0 || DateTime.Now.Ticks < servo_next_ticks) return;
            load_commands(new[] { servo_queue.Dequeue() });
            var gap = printer.settins_string?.servo_gap_ms ?? 400;
            servo_next_ticks = DateTime.Now.Ticks + gap * TimeSpan.TicksPerMillisecond;
        }

        //---------------- стол: два мотора платы 2 вместе ----------------
        void table_goto(double mm)
        {
            if (!printer.board2_active) { Console.WriteLine("Стол: плата 2 не на связи"); return; }
            var v = printer.settins_string?.table_vel ?? 20;
            var p = inv(mm);
            var prog = new List<StepperFrame>
            {
                new StepperFrame(2, 587, "I0 M" + inv(v), false, 0),
                new StepperFrame(2, 587, "I1 M" + inv(v), false, 0),
                new StepperFrame(2, 587, "I0 P" + p, false, 0),
                new StepperFrame(2, 587, "I1 P" + p, false, 0),
                new StepperFrame(0, 1, 1, 0, 0, 0)          // ждать оба мотора
            };
            printer.start_alternate_prog(prog.ToArray());
            Console.WriteLine("Стол: в положение " + p + " мм");
        }

        void table_home()
        {
            if (!printer.board2_active) { Console.WriteLine("Стол: плата 2 не на связи"); return; }
            var prog = new List<StepperFrame>
            {
                new StepperFrame(2, 587, "I0 H", false, 0),
                new StepperFrame(2, 587, "I1 H", false, 0),
                new StepperFrame(0, 1, 1, 0, 0, 0)
            };
            printer.start_alternate_prog(prog.ToArray());
            Console.WriteLine("Стол: базирование");
        }

        // хвост строки st2 для пульта: A B Z4 Z5 Z6 E4 E5 E6 (A, B — два мотора стола, мм; головки — по номерам,
        // их положение шлюз берёт с той платы, где головка стоит)
        string board2_tail()
        {
            var v = new List<string> { inv(printer.motor_mm2(0)), inv(printer.motor_mm2(1)) };
            for (int h = 3; h < 6; h++) v.Add(inv(printer.head_z_mm(h)));
            for (int h = 3; h < 6; h++) v.Add(inv(printer.head_e_mm(h)));
            return string.Join(" ", v);
        }

        // разбор общей части телеметрии: стадия базирования (send 0, последнее поле — «ZZEEs»)
        void membrane_board_state(int board, string[] vars, long cur_send)
        {
            if (home_direct_pending[board] && vars.Length > 4 && vars[4].Length > 0)
            {
                bool moving = vars[4][0] == '1';                     // какие-то моторы платы шагают
                if (moving) home_direct_seen_move[board] = true;
                else if (home_direct_seen_move[board])
                {
                    home_direct_pending[board] = false;
                    if (board == 1) printer.homed1 = true; else printer.homed2 = true;
                    Console.WriteLine("Плата " + board + ": базирование Z завершено");
                }
                else if (DateTime.Now.Ticks - home_direct_t[board] > 30 * TimeSpan.TicksPerSecond)
                    home_direct_pending[board] = false;              // так и не поехали — забыть
            }
            if (cur_send != 0 || vars.Length < 14) return;
            var f = vars[13].Trim();
            if (f.Length == 0 || !char.IsDigit(f[f.Length - 1])) return;
            int stage = f[f.Length - 1] - '0';
            if (home_stage_prev[board] > 0 && stage == 0)
            {
                if (board == 1) printer.homed1 = true; else printer.homed2 = true;
                Console.WriteLine("Плата " + board + ": базирование завершено");
            }
            home_stage_prev[board] = stage;
        }

        void push_offsets()
        {
            if (_TCPserver1 != null && _TCPserver1.connected) _TCPserver1.pushBuffer(printer.offsets_line() + "\n");
        }

        void save_printer_settings()
        {
            if (printer.settins_string != null) save_obj("settings_printer.json", printer.settins_string);
        }

        //---------------- команды ----------------
        // true — команда обработана здесь
        bool membrane_exec(string com_board)
        {
            var parts = com_board.Replace("  ", " ").Trim().Split(' ');
            var code = parts[0];
            int iarg(int k, int def = 0) { return parts.Length > k && int.TryParse(parts[k], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : def; }
            double darg(int k, double def = 0) { return parts.Length > k && double.TryParse(parts[k].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def; }

            switch (code)
            {
                case "M650":
                    set_print_mask(iarg(1, printer.print_mask), iarg(2, 1) != 0);
                    return true;
                case "M620":                                   // совместимость: одна головка 0..5
                    {
                        var t = iarg(1, -1);
                        if (t >= 0 && t < StepperPrinter.HEADS) set_print_mask(1 << t);
                        return true;
                    }
                case "M621":
                    start_park(Enumerable.Range(0, StepperPrinter.HEADS));
                    return true;
                case "M622":
                    {
                        var t = iarg(1, -1);
                        if (t >= 0 && t < StepperPrinter.HEADS) start_park(new[] { t });
                        return true;
                    }
                case "M639":
                    Console.WriteLine("M639: в мембранном принтере головки выбирает M650");
                    return true;
                case "M631":
                    start_calibration(iarg(1, 0));
                    return true;
                case "M656":
                    table_touch(parts);
                    return true;
                case "M651":
                    {
                        var n = iarg(1, 0);
                        if (n >= 1 && n <= StepperPrinter.HEADS)
                        {
                            printer.set_nozzle_dz(n - 1, darg(2));
                            printer.calibrated_mask &= ~(1 << (n - 1));
                            printer.offset_frame = printer.comp_offset(printer.cur_coordinate_system);
                            save_printer_settings();
                        }
                        push_offsets();
                        return true;
                    }
                case "M652":
                    push_offsets();
                    return true;
                case "M623":
                    {
                        var prog = new List<StepperFrame> { new StepperFrame(1, 589, "X12", false, 0) };
                        if (printer.board2_active) prog.Add(new StepperFrame(2, 589, "X12", false, 0));
                        prog.Add(new StepperFrame(0, 1, printer.board2_active ? 1 : 0, 0, 0, 0));
                        printer.start_alternate_prog(prog.ToArray());
                        Console.WriteLine("M623: базирование обеих плат");
                        return true;
                    }
                case "M624":
                    {
                        var h = iarg(1, -1);
                        if (h < 0 || h >= StepperPrinter.HEADS) return true;
                        var b = StepperPrinter.head_board(h);
                        if (b == 2 && !printer.board2_active) { Console.WriteLine("M624: плата 2 не на связи"); return true; }
                        load_commands(new[] { "num" + b + " M587 I" + printer.e_motor(h) + " J" });
                        Console.WriteLine("M624: захват шприца головки " + (h + 1));
                        return true;
                    }
                case "M625":
                    {
                        var h = iarg(1, -2);
                        var close = iarg(2, 0) != 0;
                        if (h == -1) for (int k = 0; k < StepperPrinter.HEADS; k++) queue_servo(k, close);
                        else if (h >= 0 && h < StepperPrinter.HEADS) queue_servo(h, close);
                        return true;
                    }
                case "M626":
                    {
                        var h = iarg(1, -1);
                        var heads = h >= 0 && h < StepperPrinter.HEADS ? new[] { h }
                            : Enumerable.Range(0, StepperPrinter.HEADS).Where(printer.head_selected).ToArray();
                        var prog = new List<StepperFrame>();
                        foreach (var k in heads)
                        {
                            var b = StepperPrinter.head_board(k);
                            if (b == 2 && !printer.board2_active) continue;
                            prog.Add(new StepperFrame(b, 587, "I" + printer.e_motor(k) + " H", false, 0));
                        }
                        if (prog.Count == 0) return true;
                        prog.Add(new StepperFrame(0, 1, printer.board2_active ? 1 : 0, 0, 0, 0));
                        printer.start_alternate_prog(prog.ToArray());
                        Console.WriteLine("M626: базирование поршней головок " + string.Join(", ", heads.Select(k => (k + 1).ToString())));
                        return true;
                    }
                case "M653":
                    {
                        var st = printer.settins_string;
                        var a = parts.Length > 1 ? parts[1].ToUpperInvariant() : "";
                        if (st == null) return true;
                        if (a == "W") table_goto(st.table_work_mm);
                        else if (a == "A") table_goto(st.table_away_mm);
                        else if (parts.Length > 1) table_goto(darg(1));
                        return true;
                    }
                case "M654":
                    table_home();
                    return true;
                case "M655":
                    {
                        if (!printer.board2_active) { Console.WriteLine("M655: плата 2 не на связи"); return true; }
                        var close = iarg(1, 1) != 0;
                        for (int k = 0; k < 2; k++) servo_queue.Enqueue("num2 M577 I" + (3 + k) + (close ? " U" : " O"));
                        Console.WriteLine("M655: стол " + (close ? "прижат" : "отпущен"));
                        return true;
                    }
                case "M700":
                    printer.prog_state = StepperPrinter.programm_state.STOP;
                    load_commands(new[] { "num1 M589 S" });
                    if (printer.board2_active) load_commands(new[] { "num2 M589 S" });
                    if (printer.calibrating_nossle) Console.WriteLine("Калибровка остановлена");
                    printer.calibrating_nossle = false;
                    calib_queue.Clear();
                    calib_stage = 0;
                    printer.main_alternately_commands_counter = printer.main_alternately_commands.Count + 1;
                    return true;
            }
            return false;
        }

        // Смена набора головок. До базирования платы её головки по Z не двигаются — только маски.
        // M650 <маска> [1] — сменить головки и сразу выровнять их по Z (на высоту парковки), как раньше;
        // M650 <маска> 0 — только сменить маску, без движения: выровнять головки (ведущая стоит, остальные
        // встают на её высоту над столом) шлюз сам добавит перед первым же перемещением (align_before_move)
        void set_print_mask(int mask, bool move_now = true)
        {
            mask &= (1 << StepperPrinter.HEADS) - 1;
            if (mask == 0)
            {
                Console.WriteLine("M650 0: не выбрано ни одной головки — пропущено");
                return;
            }
            bool changed = mask != printer.print_mask;
            bool move = move_now && changed && (printer.homed1 || printer.homed2);
            var prog = printer.mask_change_prog(mask, move && printer.homed1, move && printer.homed2);
            printer.cur_coordinate_system = printer.dest_coordinate_system;
            printer.offset_frame = printer.comp_offset(printer.cur_coordinate_system);
            if (move) printer.mask_aligned = true;
            else if (changed && !move_now) printer.mask_aligned = StepperPrinter.heads_in(mask) <= 1;
            Console.WriteLine("Печатают головки: " + printer.mask_string() +
                              (move ? "" : !move_now && !printer.mask_aligned ? " (без движения; по Z выровняются перед первым перемещением)" : " (без движения Z)"));
            if (move) printer.start_alternate_prog(prog);
            else
            {
                // только маски буфера
                foreach (var fr in prog)
                    if (fr.com_num == 588) load_commands(fr.get_commands(printer));
            }
        }

        void start_park(IEnumerable<int> heads)
        {
            var s = printer.settins_string;
            if (s == null) return;
            var prog = new List<StepperFrame>();
            foreach (var h in heads)
            {
                var b = StepperPrinter.head_board(h);
                if (b == 2 && !printer.board2_active) continue;
                prog.Add(new StepperFrame(b, 587, "I" + printer.z_motor(h) + " P" + inv(s.z_park_mm[h]), false, 0));
            }
            prog.Add(new StepperFrame(0, 1, printer.board2_active ? 1 : 0, 0, 0, 0));
            printer.start_alternate_prog(prog.ToArray());
        }

        //---------------- калибровка высот сопел лазером ----------------
        // Луч один и идёт вдоль X мимо всех головок. Тонкое сопло, опускаемое по Z в номинальной Y, легко
        // проходит мимо луча, поэтому сначала ищется Y. Для каждой головки h по очереди (в маске только она):
        //  1. к лучу: X = calibrate_nossle_x[0] — одна для всех головок (луч идёт вдоль X через все сопла:
        //     при одном X каретки каждое сопло пересекает луч в своём месте), Y = номинал − calib_y_span,
        //     Z = calibrate_nossle_z[0] (над лучом);
        //  2. змейка: проход по Y через номинал на другую сторону (±calib_y_span) с поиском (C1); не перекрыло —
        //     Z вниз на calib_z_step и проход обратно; и так до перекрытия, но не ниже calibrate_nossle_z[1].
        //     Перекрыло на Z = zf — кончик сопла ниже луча не больше чем на calib_z_step;
        //  3. края по Y (если calib_y_span > 0): Z на calib_y_depth ниже zf, отход в −Y, медленно в +Y до
        //     перекрытия → y1; отход в +Y, в −Y до перекрытия → y2; ось сопла yc = (y1 + y2) / 2
        //     (запаздывание датчика с двух сторон одинаково и сокращается);
        //  4. точно Z: подъём на calib_z_clear выше последнего прохода без перекрытия (zf + calib_z_step),
        //     Y = yc, опускание до перекрытия → nozzle_z_hit[h].
        // calib_y_span = 0 — без поиска по Y: Z опускается в номинальной Y до перекрытия (как раньше).
        // Поиск по Y останавливает плата 1 сама; Z головок 1–3 (плата 2) — шлюз по сети, поэтому
        // для них скорость calib_vel_board2. Флаг поиска платы 1 (M589 C1) перед каждым поиском
        // взводится только после того, как телеметрия показала C0 — чтобы не поймать старое «найдено».
        const int ST_NEXT = 0, ST_TO_BEAM = 1, ST_Z1_START = 2, ST_Z1_RUN = 3, ST_Z1_HIT = 4,
                  ST_YA_START = 5, ST_YA_RUN = 6, ST_YA_HIT = 7, ST_YB_START = 8, ST_YB_RUN = 9, ST_YB_HIT = 10,
                  ST_Z2_START = 11, ST_Z2_RUN = 12, ST_Z2_HIT = 13, ST_RAISED = 14,
                  ST_SW_START = 15, ST_SW_RUN = 16, ST_SW_HIT = 17;
        double calib_z1 = 0, calib_ya = 0, calib_yn = 0;
        double calib_sw_z = 0;      // Z текущего прохода змейки
        int calib_sw_dir = 1;       // направление прохода: +1 — из −Y в +Y
        int calib_sw_n = 0;         // номер прохода (0 — первый, на calibrate_nossle_z[0])
        int calib_all = 0;          // маска всех калибруемых в этом запуске головок

        void start_calibration(int n)
        {
            var s = printer.settins_string;
            if (s == null) return;
            calib_queue.Clear();
            if (n >= 1 && n <= StepperPrinter.HEADS) calib_queue.Add(n - 1);
            else
                for (int h = 0; h < StepperPrinter.HEADS; h++)
                    if (printer.head_selected(h)) calib_queue.Add(h);
            if (calib_queue.Count == 0) { Console.WriteLine("M631: нет головок для калибровки"); return; }
            if (!printer.homed1) Console.WriteLine("M631: внимание — базирование платы 1 в этом сеансе не выполнялось");
            calib_restore_mask = printer.print_mask;
            calib_all = 0;
            foreach (var hh in calib_queue) calib_all |= 1 << hh;
            calib_stage = ST_NEXT;
            printer.calibrating_nossle = true;
            calib_t = DateTime.Now.Ticks;
            Console.WriteLine("Калибровка высот сопел: головки " + string.Join(", ", calib_queue.Select(h => (h + 1).ToString())) +
                (s.calib_y_span > 0 ? " (сначала Y: змейка ±" + inv(s.calib_y_span) + " мм, шаг Z " + inv(s.calib_z_step) + " мм)" : " (только Z)"));
        }

        void calib_next_stage(int stage)
        {
            calib_stage = stage;
            calib_t = DateTime.Now.Ticks;
            Console.WriteLine("Калибровка головки " + (calib_head + 1) + ": этап " + stage);
        }

        // программа перемещения от текущей точки через точки pts (x, y, z, скорость); c — флаг поиска
        // платы 1 в начале (calib_off() — выключить, calib_on() — останавливаться при перекрытии луча)
        void calib_move(string c, params (double x, double y, double z, double v)[] pts)
        {
            var prog = new List<StepperFrame>();
            prog.Add(new StepperFrame(1, 589, c, false));
            var cur = printer.cur_frame.clone();
            cur.vel = printer.jog_xyz_vel;
            prog.Add(cur);
            foreach (var p in pts) prog.Add(new StepperFrame(new Point3d_GL(p.x, p.y, p.z), 0, p.v));
            printer.start_alternate_prog(prog.ToArray());
        }

        // флаги поиска платы 1 для входа лазера calib_laser: C — вход 0 (PB6), A — вход 1 (PB7);
        // выключаются всегда оба. calib_found — состояние этого поиска из телеметрии (0 / 1 взведён / 2 перекрыто)
        string calib_on() { return printer.settins_string?.calib_laser == 1 ? "A1" : "C1"; }
        string calib_off() { return "A0 C0"; }
        int calib_found() { return printer.settins_string?.calib_laser == 1 ? printer.calibr_x : printer.calibr_z; }

        bool search_stage(int st)
        {
            return st == ST_Z1_RUN || st == ST_SW_RUN || st == ST_YA_RUN || st == ST_YB_RUN || st == ST_Z2_RUN;
        }
        // Y головки calib_head на стороне dir от номинала
        double calib_side(int dir) { return calib_yn + dir * printer.settins_string!.calib_y_span; }

        void calib_fail(string why)
        {
            Console.WriteLine("Калибровка головки " + (calib_head + 1) + ": " + why + " — пропущена");
            raise_after_calib();
        }

        void membrane_calib_step(bool commands_load, bool printer_work)
        {
            if (!printer.calibrating_nossle) return;
            var s = printer.settins_string!;
            var h = calib_head;
            var hb = StepperPrinter.head_board(h);

            // перекрытие луча ловим сразу, не дожидаясь очередей: плату 2 надо остановить немедленно
            // (её кольцевой буфер — Z головок 1–3 или просто кадры с той же Z, пока плата 1 ищет по Y)
            if (search_stage(calib_stage) && calib_found() == 2 && !calib_hit_seen)
            {
                calib_hit_seen = true;
                if (printer.board2_active) load_commands(new[] { "num2 M589 S" });
                calib_next_stage(calib_stage + 1);
                return;
            }

            if (DateTime.Now.Ticks - calib_t > CALIB_STAGE_TIMEOUT_TICKS)
            {
                Console.WriteLine("Калибровка головки " + (h + 1) + ": превышено время этапа " + calib_stage + " — остановлено");
                load_commands(new[] { "num1 M589 " + calib_off() });
                calib_queue.Clear();
                calib_stage = ST_NEXT;
                finish_calibration();
                return;
            }

            if (!commands_load || printer_work) return;
            bool idle = printer.prog_state == StepperPrinter.programm_state.STOP;
            bool settled = DateTime.Now.Ticks - calib_t >= TimeSpan.TicksPerSecond / 3 && !(printer.board2_active && printer.all_steps2 == 1);
            var vz = hb == 2 ? s.calib_vel_board2 : s.calib_vel;          // Z с поиском луча
            var vzm = Math.Min(s.calib_z_move_vel, printer.jog_xyz_vel);  // Z без поиска
            var x = s.calibrate_nossle_x[0];          // одна X для всех: шаг головок по X не нужен

            switch (calib_stage)
            {
                case ST_NEXT:                             // следующая головка
                    if (!idle) return;
                    if (calib_queue.Count == 0) { finish_calibration(); return; }
                    calib_head = calib_queue[0];
                    calib_queue.RemoveAt(0);
                    h = calib_head;
                    if (StepperPrinter.head_board(h) == 2 && !printer.board2_active)
                    {
                        Console.WriteLine("Калибровка головки " + (h + 1) + ": плата 2 не на связи — пропущена");
                        return;
                    }
                    {
                        // Z выше calibrate_nossle_z[0] не поднимаем (над точкой калибровки может быть мало места):
                        // калибруемые головки, которые ниже неё, поднимаются до неё — чтобы их сопла не
                        // перекрывали луч, пока ищется эта; остальные головки не трогаем. Маска — без движения Z.
                        var z0 = s.calibrate_nossle_z[0];
                        var prog = new List<StepperFrame>();
                        for (int hh = 0; hh < StepperPrinter.HEADS; hh++)
                        {
                            if ((calib_all >> hh & 1) == 0) continue;
                            var b = StepperPrinter.head_board(hh);
                            if (b == 2 && !printer.board2_active) continue;
                            if (printer.head_z_mm(hh) >= z0 - 0.01) continue;
                            prog.Add(new StepperFrame(b, 587, "I" + printer.z_motor(hh) + " P" + z0.ToString(CultureInfo.InvariantCulture), false, 0));
                        }
                        if (prog.Count > 0) prog.Add(new StepperFrame(0, 1, printer.board2_active ? 1 : 0, 0, 0, 0));   // ждать обе платы
                        prog.AddRange(printer.mask_change_prog(1 << h, false, false));
                        printer.start_alternate_prog(prog.ToArray());
                    }
                    calib_next_stage(ST_TO_BEAM);
                    break;

                case ST_TO_BEAM:                          // к лучу: над ним; с поиском по Y — сбоку (номинал − span)
                    if (!idle) return;
                    {
                        printer.cur_coordinate_system = StepperPrinter.coordinate_system.INTERNAL;
                        printer.offset_frame = printer.comp_offset(printer.cur_coordinate_system);
                        calib_yn = s.calibrate_nossle_y[0] - s.head_pitch_y[h];
                        calib_sw_dir = 1;
                        calib_sw_n = 0;
                        calib_sw_z = s.calibrate_nossle_z[0];
                        var y0 = s.calib_y_span > 0 ? calib_side(-1) : calib_yn;
                        var cur = printer.cur_frame.p_xyz;
                        var zt = Math.Max(calib_sw_z, cur.z);
                        calib_move(calib_off(), (cur.x, cur.y, zt, vzm), (x, y0, zt, printer.jog_xyz_vel),
                                   (x, y0, calib_sw_z, vzm));
                    }
                    calib_next_stage(s.calib_y_span > 0 ? ST_SW_START : ST_Z1_START);
                    break;

                case ST_SW_START:                         // проход змейки на другую сторону с поиском
                    if (!idle || calib_found() != 0) return;
                    if (printer.beam_blocked == 1)
                    {
                        calib_fail("сбоку от сопла (Y " + inv(printer.motor_mm(1)) + ", Z " + inv(calib_sw_z) +
                                   ") луч перекрыт — увеличьте calib_y_span или проверьте, что луч ничем не загорожен");
                        return;
                    }
                    calib_hit_seen = false;
                    { var c = printer.cur_frame.p_xyz; calib_move(calib_on(), (c.x, calib_side(calib_sw_dir), c.z, s.calib_y_sweep_vel)); }
                    calib_next_stage(ST_SW_RUN);
                    break;

                case ST_SW_RUN:                           // проход без перекрытия — ниже на шаг и обратно
                    if (!idle) return;
                    {
                        var zn = calib_sw_z - s.calib_z_step;
                        if (zn < s.calibrate_nossle_z[1])
                        {
                            calib_fail("змейка дошла до Z " + inv(s.calibrate_nossle_z[1]) + ", луч не перекрыт — сопло выше луча " +
                                       "(опустите calibrate_nossle_z[1]) или в стороне по Y дальше calib_y_span (проверьте head_pitch_y)");
                            return;
                        }
                        calib_sw_z = zn;
                        calib_sw_dir = -calib_sw_dir;
                        calib_sw_n++;
                        var c = printer.cur_frame.p_xyz;
                        calib_move(calib_off(), (c.x, c.y, calib_sw_z, vzm));
                    }
                    calib_next_stage(ST_SW_START);
                    break;

                case ST_SW_HIT:                           // змейка задела сопло на Z прохода
                    if (!settled) return;
                    if (calib_sw_n == 0)
                    {
                        calib_fail("сопло перекрыло луч уже на первом проходе (Z " + inv(calib_sw_z) +
                                   ") — неизвестно, где кончик; поднимите calibrate_nossle_z[0]");
                        return;
                    }
                    calib_z1 = calib_sw_z;
                    Console.WriteLine("Головка " + (h + 1) + ": змейка — сопло на Y " + inv(printer.motor_mm(1)) + ", Z " + inv(calib_z1) +
                                      " (проход " + (calib_sw_n + 1) + ")");
                    {                                     // чуть ниже и в сторону −Y — к поиску краёв
                        var c = printer.cur_frame.p_xyz;
                        var zd = Math.Max(calib_z1 - s.calib_y_depth, s.calibrate_nossle_z[1]);
                        calib_move(calib_off(), (c.x, c.y, zd, vzm), (c.x, calib_side(-1), zd, printer.jog_xyz_vel));
                    }
                    calib_next_stage(ST_YA_START);
                    break;

                case ST_Z1_START:                         // без поиска по Y: Z вниз в номинальной Y до перекрытия
                    if (!idle || calib_found() != 0) return;
                    if (printer.beam_blocked == 1) { calib_fail("луч перекрыт ещё над ним (Z " + inv(s.calibrate_nossle_z[0]) + ") — поднимите calibrate_nossle_z[0]"); return; }
                    calib_hit_seen = false;
                    { var c = printer.cur_frame.p_xyz; calib_move(calib_on(), (c.x, c.y, s.calibrate_nossle_z[1], vz)); }
                    calib_next_stage(ST_Z1_RUN);
                    break;

                case ST_Z1_RUN:                           // дошли до низа, а луч цел — головки нет или она выше
                    if (!idle) return;
                    calib_fail("луч не перекрыт до Z " + inv(s.calibrate_nossle_z[1]));
                    break;

                case ST_Z1_HIT:                           // без поиска по Y: это и есть результат
                    if (!settled) return;
                    calib_save(printer.head_z_mm(h), double.NaN);
                    raise_after_calib();
                    break;

                case ST_YA_START:                         // из −Y в +Y до перекрытия
                    if (!idle || calib_found() != 0) return;
                    if (printer.beam_blocked == 1) { calib_fail("в стороне (Y − " + inv(s.calib_y_span) + ") луч всё ещё перекрыт — увеличьте calib_y_span"); return; }
                    calib_hit_seen = false;
                    { var c = printer.cur_frame.p_xyz; calib_move(calib_on(), (c.x, calib_side(1), c.z, s.calib_y_vel)); }
                    calib_next_stage(ST_YA_RUN);
                    break;

                case ST_YA_RUN:
                case ST_YB_RUN:
                    if (!idle) return;
                    calib_fail("проход по Y без перекрытия луча, хотя змейка его нашла — сопло на краю луча (увеличьте calib_y_depth)");
                    break;

                case ST_YA_HIT:                           // край 1 найден — в сторону +Y
                    if (!settled) return;
                    calib_ya = printer.motor_mm(1);
                    { var c = printer.cur_frame.p_xyz; calib_move(calib_off(), (c.x, calib_side(1), c.z, printer.jog_xyz_vel)); }
                    calib_next_stage(ST_YB_START);
                    break;

                case ST_YB_START:                         // из +Y в −Y до перекрытия
                    if (!idle || calib_found() != 0) return;
                    if (printer.beam_blocked == 1) { calib_fail("в стороне (Y + " + inv(s.calib_y_span) + ") луч всё ещё перекрыт — увеличьте calib_y_span"); return; }
                    calib_hit_seen = false;
                    { var c = printer.cur_frame.p_xyz; calib_move(calib_on(), (c.x, calib_side(-1), c.z, s.calib_y_vel)); }
                    calib_next_stage(ST_YB_RUN);
                    break;

                case ST_YB_HIT:                           // край 2 найден — ось посередине; вверх и на ось
                    if (!settled) return;
                    {
                        var yb = printer.motor_mm(1);
                        var yc = (calib_ya + yb) / 2;
                        var w = Math.Abs(yb - calib_ya);
                        Console.WriteLine("Головка " + (h + 1) + ": края по Y " + inv(calib_ya) + " и " + inv(yb) + ", ось " + inv(yc) +
                                          " (номинал " + inv(calib_yn) + ", отличие " + inv(yc - calib_yn) + "), ширина тени " + inv(w));
                        if (s.laser_calibr_max_width > 0 && w > s.laser_calibr_max_width)
                        {
                            calib_fail("тень шире laser_calibr_max_width (" + inv(w) + " > " + inv(s.laser_calibr_max_width) + ") — похоже на ложное срабатывание");
                            return;
                        }
                        s.nozzle_y_axis[h] = yc;
                        var c = printer.cur_frame.p_xyz;
                        // выше прохода, где луч был цел, но не выше calibrate_nossle_z[0]
                        var zu = Math.Min(calib_z1 + s.calib_z_step + s.calib_z_clear, s.calibrate_nossle_z[0]);
                        calib_move(calib_off(), (c.x, c.y, zu, vzm), (c.x, yc, zu, printer.jog_xyz_vel));
                    }
                    calib_next_stage(ST_Z2_START);
                    break;

                case ST_Z2_START:                         // точно: Z вниз над осью до перекрытия
                    if (!idle || calib_found() != 0) return;
                    if (printer.beam_blocked == 1) { calib_fail("над осью (Z " + inv(printer.head_z_mm(h)) + ") луч перекрыт — увеличьте calib_z_clear"); return; }
                    calib_hit_seen = false;
                    { var c = printer.cur_frame.p_xyz; calib_move(calib_on(), (c.x, c.y, s.calibrate_nossle_z[1], vz)); }
                    calib_next_stage(ST_Z2_RUN);
                    break;

                case ST_Z2_RUN:
                    if (!idle) return;
                    calib_fail("над осью луч не перекрыт до Z " + inv(s.calibrate_nossle_z[1]));
                    break;

                case ST_Z2_HIT:                           // результат
                    if (!settled) return;
                    calib_save(printer.head_z_mm(h), s.nozzle_y_axis[h]);
                    raise_after_calib();
                    break;

                case ST_RAISED:                           // подъём выполнен
                    if (!idle) return;
                    calib_next_stage(ST_NEXT);
                    break;
            }
        }

        void calib_save(double z_hit, double y_axis)
        {
            var s = printer.settins_string!;
            var h = calib_head;
            s.nozzle_z_hit[h] = z_hit;
            s.nozzle_hit_ok[h] = true;
            printer.calibrated_mask |= 1 << h;
            printer.tool_calibrated_auto[h] = true;
            printer.update_head_offsets();
            save_printer_settings();
            Console.WriteLine("Головка " + (h + 1) + ": сопло перекрыло луч на Z " + inv(z_hit) +
                              (double.IsNaN(y_axis) ? "" : " над осью Y " + inv(y_axis)) +
                              ", касание стола Z " + inv(printer.nozzle_table_laser(h)) +
                              (printer.table_ok(h) ? "" : " (луч → стол не измерено у этой головки)") +
                              ", поправка " + inv(printer.nozzle_dz(h)));
            push_offsets();
        }

        void raise_after_calib()
        {
            var s = printer.settins_string!;
            var c = printer.cur_frame.p_xyz;
            // подъём только до calibrate_nossle_z[0] (выше может не быть места)
            calib_move(calib_off(), (c.x, c.y, Math.Max(s.calibrate_nossle_z[0], c.z),
                                     Math.Min(s.calib_z_move_vel, printer.jog_xyz_vel)));
            calib_next_stage(ST_RAISED);
        }

        void finish_calibration()
        {
            printer.calibrating_nossle = false;
            calib_stage = ST_NEXT;
            // прежняя маска; её головки выравниваются по высоте (сопла на одной высоте над столом) так, чтобы
            // самая верхняя встала на calibrate_nossle_z[0], а не на парковку — выше может не быть места.
            // Остальные головки остаются где есть.
            if (calib_restore_mask != 0)
            {
                var lead = StepperPrinter.lead_of(calib_restore_mask);
                double up = 0;
                for (int hh = 0; hh < StepperPrinter.HEADS; hh++)
                    if ((calib_restore_mask >> hh & 1) != 0)
                        up = Math.Max(up, printer.nozzle_table(hh) - printer.nozzle_table(lead));
                printer.start_alternate_prog(printer.mask_change_prog(calib_restore_mask, printer.homed1, printer.homed2,
                                                                      printer.settins_string!.calibrate_nossle_z[0] - up, calib_restore_mask));
            }
            printer.cur_coordinate_system = printer.dest_coordinate_system;
            printer.offset_frame = printer.comp_offset(printer.cur_coordinate_system);
            push_offsets();
            Console.WriteLine("Калибровка высот сопел завершена: " + printer.offsets_line());
        }

        // M656 <n> — запомнить касание стола головкой n: сопло опущено до стола (лист бумаги)
        // M656 <n> <мм> — задать расстояние «луч → стол» вручную; M656 <n> X — забыть
        void table_touch(string[] parts)
        {
            var s = printer.settins_string;
            if (s == null) return;
            int n = 0;
            if (parts.Length > 1) int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
            if (n < 1 || n > StepperPrinter.HEADS) { Console.WriteLine("M656: номер головки 1..6"); return; }
            var h = n - 1;
            if (parts.Length > 2 && parts[2].ToUpperInvariant() == "X")
            {
                s.table_dz_ok[h] = false;
                Console.WriteLine("Головка " + n + ": расстояние «луч → стол» сброшено");
            }
            else if (parts.Length > 2)
            {
                if (!double.TryParse(parts[2].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var dz))
                { Console.WriteLine("M656: не число — " + parts[2]); return; }
                s.table_dz[h] = dz;
                s.table_dz_ok[h] = true;
                Console.WriteLine("Головка " + n + ": луч → стол задано " + inv(s.table_dz[h]) + " мм");
            }
            else
            {
                if (!s.nozzle_hit_ok[h]) { Console.WriteLine("M656: головка " + n + " ещё не откалибрована лазером (M631) — касание не к чему привязать"); return; }
                if (StepperPrinter.head_board(h) == 2 && !printer.board2_active) { Console.WriteLine("M656: плата 2 не на связи"); return; }
                var zt = printer.head_z_mm(h);
                s.table_dz[h] = zt - s.nozzle_z_hit[h];
                s.table_dz_ok[h] = true;
                Console.WriteLine("Головка " + n + ": касание стола на Z " + inv(zt) + ", луч на Z " + inv(s.nozzle_z_hit[h]) +
                                  " → луч → стол " + inv(s.table_dz[h]) + " мм");
            }
            printer.update_head_offsets();
            printer.offset_frame = printer.comp_offset(printer.cur_coordinate_system);
            save_printer_settings();
            push_offsets();
        }
    }
}
