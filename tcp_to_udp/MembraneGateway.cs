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
    //   M652             — прислать поправки строкой «off dz1 … dz6 <маска откалиброванных>»
    //   M700             — стоп: программа, калибровка, обе платы
    // Плата 2: 192.168.10.211:52100 (прошивка NUM_BOARD 2), ответы — на порт 50001 этого ПК.
    partial class Udp_to_tcp
    {
        string ip2 = "192.168.10.211";
        int port_udp2 = 52100;
        int port_local2 = 50001;

        long board2_last_rx = 0;                      // DateTime.Ticks последней телеметрии платы 2
        const long BOARD2_TIMEOUT_TICKS = 2 * TimeSpan.TicksPerSecond;

        int[] home_stage_prev = new int[3];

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
                Console.WriteLine("Плата 2 не отвечает — работаю без неё (головки 4–6 и стол недоступны)");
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
                load_commands(new[] { "num2 M587 I" + i + " X" + st.soft_min_pos2[i] + " Y" + st.soft_max_pos2[i] + " Z0" });
            }
            load_commands(new[] { "num2 M588 K" + printer.z_mask_of(2, printer.print_mask) + " L" + printer.e_mask_of(2, printer.print_mask) });
        }

        // хвост строки st2 для пульта: A B Z4 Z5 Z6 E4 E5 E6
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
                    set_print_mask(iarg(1, printer.print_mask));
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
        void set_print_mask(int mask)
        {
            mask &= (1 << StepperPrinter.HEADS) - 1;
            if (mask == 0)
            {
                Console.WriteLine("M650 0: не выбрано ни одной головки — пропущено");
                return;
            }
            bool move = mask != printer.print_mask && (printer.homed1 || printer.homed2);
            var prog = printer.mask_change_prog(mask, printer.homed1, printer.homed2);
            printer.cur_coordinate_system = printer.dest_coordinate_system;
            printer.offset_frame = printer.comp_offset(printer.cur_coordinate_system);
            Console.WriteLine("Печатают головки: " + printer.mask_string() + (move ? "" : " (без движения Z)"));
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
        // Луч идёт вдоль X. Для головки h: только она в маске → каретка в точку над лучом
        // (calibrate_nossle_x/y[0] минус шаг головки head_pitch_x/y[h]) на высоте calibrate_nossle_z[0] →
        // поиск: Z опускается со скоростью calib_vel (головки 4–6 — calib_vel_board2) до calibrate_nossle_z[1], пока луч не перекроется
        // (плата 1 останавливает буфер сама; для головок 4–6 шлюз тут же останавливает плату 2) →
        // машинная Z головки в момент перекрытия = nozzle_z_hit[h].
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
            calib_stage = 0;
            printer.calibrating_nossle = true;
            calib_t = DateTime.Now.Ticks;
            Console.WriteLine("Калибровка высот сопел: головки " + string.Join(", ", calib_queue.Select(h => (h + 1).ToString())));
        }

        void calib_next_stage(int stage)
        {
            calib_stage = stage;
            calib_t = DateTime.Now.Ticks;
            Console.WriteLine("Калибровка головки " + (calib_head + 1) + ": этап " + stage);
        }

        void membrane_calib_step(bool commands_load, bool printer_work)
        {
            if (!printer.calibrating_nossle) return;
            var s = printer.settins_string!;
            var h = calib_head;
            var hb = StepperPrinter.head_board(h);

            // перекрытие луча ловим сразу, не дожидаясь очередей: плату 2 надо остановить немедленно
            if (calib_stage == 3 && printer.calibr_z == 2 && !calib_hit_seen)
            {
                calib_hit_seen = true;
                if (hb == 2) load_commands(new[] { "num2 M589 S" });
                calib_next_stage(4);
                return;
            }

            if (DateTime.Now.Ticks - calib_t > CALIB_STAGE_TIMEOUT_TICKS)
            {
                Console.WriteLine("Калибровка головки " + (h + 1) + ": превышено время этапа " + calib_stage + " — остановлено");
                load_commands(new[] { "num1 M589 C0" });
                calib_queue.Clear();
                calib_stage = 0;
                finish_calibration();
                return;
            }

            if (!commands_load || printer_work) return;
            bool idle = printer.prog_state == StepperPrinter.programm_state.STOP;

            switch (calib_stage)
            {
                case 0:                                   // следующая головка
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
                    calib_hit_seen = false;
                    printer.start_alternate_prog(printer.mask_change_prog(1 << h, true, printer.board2_active));
                    calib_next_stage(1);
                    break;

                case 1:                                   // к лучу
                    if (!idle) return;
                    {
                        printer.cur_coordinate_system = StepperPrinter.coordinate_system.INTERNAL;
                        printer.offset_frame = printer.comp_offset(printer.cur_coordinate_system);
                        var x = s.calibrate_nossle_x[0] - s.head_pitch_x[h];
                        var y = s.calibrate_nossle_y[0] - s.head_pitch_y[h];
                        var z0 = s.calibrate_nossle_z[0];
                        var prog = new List<StepperFrame>();
                        var cur = printer.cur_frame.clone();
                        cur.vel = printer.jog_xyz_vel;
                        prog.Add(cur);
                        if (cur.p_xyz.z < z0) prog.Add(new StepperFrame(new Point3d_GL(cur.p_xyz.x, cur.p_xyz.y, z0), 0, printer.jog_xyz_vel));
                        prog.Add(new StepperFrame(new Point3d_GL(x, y, Math.Max(z0, cur.p_xyz.z)), 0, printer.jog_xyz_vel));
                        prog.Add(new StepperFrame(new Point3d_GL(x, y, z0), 0, printer.jog_xyz_vel));
                        printer.start_alternate_prog(prog.ToArray());
                    }
                    calib_next_stage(2);
                    break;

                case 2:                                   // поиск: Z вниз до перекрытия луча
                    if (!idle) return;
                    {
                        var prog = new List<StepperFrame>();
                        prog.Add(new StepperFrame(1, 589, "C1", false));
                        var cur = printer.cur_frame.clone();
                        prog.Add(cur);
                        var v = hb == 2 ? s.calib_vel_board2 : s.calib_vel;
                        prog.Add(new StepperFrame(new Point3d_GL(cur.p_xyz.x, cur.p_xyz.y, s.calibrate_nossle_z[1]), 0, v));
                        printer.start_alternate_prog(prog.ToArray());
                    }
                    calib_next_stage(3);
                    break;

                case 3:                                   // дошли до низа, а луч цел — головки нет или она выше
                    if (!idle) return;
                    Console.WriteLine("Калибровка головки " + (h + 1) + ": луч не перекрыт до Z " + inv(s.calibrate_nossle_z[1]) + " — пропущена");
                    raise_after_calib();
                    break;

                case 4:                                   // луч перекрыт: ждём остановки и свежего положения
                    if (hb == 2 && printer.all_steps2 == 1) return;
                    if (DateTime.Now.Ticks - calib_t < TimeSpan.TicksPerSecond / 3) return;
                    {
                        var z_hit = printer.head_z_mm(h);
                        s.nozzle_z_hit[h] = z_hit;
                        s.nozzle_hit_ok[h] = true;
                        printer.calibrated_mask |= 1 << h;
                        printer.tool_calibrated_auto[h] = true;
                        printer.update_head_offsets();
                        save_printer_settings();
                        Console.WriteLine("Головка " + (h + 1) + ": сопло перекрыло луч на Z " + inv(z_hit) + " (поправка " + inv(printer.nozzle_dz(h)) + ")");
                        push_offsets();
                    }
                    raise_after_calib();
                    break;

                case 5:                                   // подъём выполнен
                    if (!idle) return;
                    calib_next_stage(0);
                    break;
            }
        }

        void raise_after_calib()
        {
            var s = printer.settins_string!;
            var prog = new List<StepperFrame>();
            prog.Add(new StepperFrame(1, 589, "C0", false));
            var cur = printer.cur_frame.clone();
            prog.Add(cur);
            prog.Add(new StepperFrame(new Point3d_GL(cur.p_xyz.x, cur.p_xyz.y, Math.Max(s.calibrate_nossle_z[0], cur.p_xyz.z + 10)), 0, printer.jog_xyz_vel));
            printer.start_alternate_prog(prog.ToArray());
            calib_next_stage(5);
        }

        void finish_calibration()
        {
            printer.calibrating_nossle = false;
            calib_stage = 0;
            if (calib_restore_mask != 0)
                printer.start_alternate_prog(printer.mask_change_prog(calib_restore_mask, printer.homed1, printer.homed2));
            printer.cur_coordinate_system = printer.dest_coordinate_system;
            printer.offset_frame = printer.comp_offset(printer.cur_coordinate_system);
            push_offsets();
            Console.WriteLine("Калибровка высот сопел завершена: " + printer.offsets_line());
        }
    }
}
