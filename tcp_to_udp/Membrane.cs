using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace tcp_to_udp
{
    //================ Мембранный принтер: 6 головок на одной каретке, две платы ================
    // По схеме: плата 1 (num1, «R»): X, Y, головки 4–6, лазер; плата 2 (num2, «L»): стол (два мотора), головки 1–3.
    // Моторы на обеих платах: 0, 1 — X/Y или стол; 2 Z, 3 E, 4 Z, 5 E, 6 Z, 7 E (первая, вторая, третья головка платы).
    // Выбранные головки (print_mask, бит 0 — головка 1) печатают одновременно: кадр несёт Z и E
    // «ведущей» головки (младшей из маски); прошивка раздаёт их всем Z/E своей маски, каждой —
    // со своим сдвигом. Шлюз шлёт каждый кадр движения обеим платам (одинаковые W, I, J).
    // Высоты сопел: nozzle_z_hit[h] — машинная Z головки h, при которой сопло перекрывает луч
    // лазера. table_dz[h] — сколько от этой Z до касания соплом стола (машинная Z касания минус
    // nozzle_z_hit[h]); у каждой головки своё: луч не строго параллелен столу, стол не идеально ровный.
    // nozzle_table(h) = nozzle_z_hit[h] + table_dz[h] — машинная Z головки h, при которой сопло на столе.
    // Разница высот двух головок при печати = разница их nozzle_table. table_dz меряется один раз
    // (M656), после замены сопла достаточно снова найти луч (M631).
    public partial class StepperPrinter
    {
        public const int HEADS = 6;
        public const int TOOLS_COUNT = HEADS;

        public int print_mask = 0b000111;            // какие головки печатают
        public long[] all_pos2 = new long[8];        // плата 2: все 8 моторов (шаги)
        public bool board2_active = false;           // плата 2 на связи (ставит шлюз по телеметрии)
        public long ring_write_max1 = 0;             // плата 1: кадров можно записать (lookup + выполнено)
        public long ring_write_max2 = 0;             // плата 2: то же
        public int calibrated_mask = 0;              // головки, откалиброванные лазером в этом сеансе
        public int sync_lag = 0;                     // насколько кадров плата 2 отстаёт от платы 1
        public bool homed1 = false;                  // базирование платы 1 выполнено в этом сеансе
        public bool homed2 = false;                  // то же для платы 2
        public double table_vel = 20;                // скорость поворота стола по умолчанию, °/с
        public int beam_blocked = -1;                // луч лазера перекрыт (1) / свободен (0) / нет данных (-1)
        // головки маски выровнены по Z (на одной высоте над столом). false — маску сменили без движения
        // (M650 <маска> 0): перед первым перемещением start_alternate_prog сначала выровняет их
        public bool mask_aligned = true;
        public static int heads_in(int mask) { int n = 0; for (int h = 0; h < HEADS; h++) if ((mask >> h & 1) != 0) n++; return n; }

        // Команда плате board от пульта: ход Z головки из маски напрямую (M587 I<z> S<ход>, не S0) сдвигает её
        // относительно остальных — перед следующим движением по траектории их надо выровнять снова
        public void note_direct_cmd(int board, string body)
        {
            if (!mask_aligned || heads_in(print_mask) <= 1) return;   // уже ждём выравнивания / одна головка
            if (!body.StartsWith("M587")) return;
            int motor = -1; double s = 0; bool has_s = false;
            foreach (var t in body.Split(' '))
            {
                if (t.Length < 2) continue;
                if (t[0] == 'I') int.TryParse(t.Substring(1), out motor);
                else if (t[0] == 'S') has_s = double.TryParse(t.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out s);
            }
            if (!has_s || s == 0 || motor < 0) return;
            for (int h = 0; h < HEADS; h++)
                if (in_mask(h, print_mask) && head_board(h) == board && z_motor(h) == motor) { mask_aligned = false; return; }
        }

        // Выравнивание головок маски без движения ведущей: остальные встают на её высоту над столом
        // (Z ведущей + разница nozzle_table). Только головки маски, только на отбазированных платах.
        public StepperFrame[] align_prog()
        {
            var lead = lead_of(print_mask);
            if (lead < 0) return new StepperFrame[0];
            var hb = head_board(lead);
            if ((hb == 1 && !homed1) || (hb == 2 && !homed2)) return new StepperFrame[0];
            var prog = mask_change_prog(print_mask, homed1, homed2, head_z_mm(lead), print_mask);
            Console.WriteLine("Выравниваю головки " + mask_string() + " по Z ведущей " + (lead + 1) + " перед перемещением");
            return prog;
        }

        // Ручное перемещение при невыровненных головках: Z ведущей каждой платы считается от её текущего
        // положения (телеметрия) — разница с ведущей маски такая, какая есть сейчас. Головки остаются
        // невыровненными (mask_aligned = false): печать и «Перейти в 0» выровняют их как обычно.
        public double[] live_dz = new double[3];
        public bool live_dz_on = false;
        public void keep_heads_z()
        {
            var zt = head_z_mm(tool_active);
            for (int b = 1; b <= 2; b++)
            {
                var lb = board_lead(b, print_mask);
                live_dz[b] = lb >= 0 ? head_z_mm(lb) - zt : 0;
            }
            if (!live_dz_on) Console.WriteLine("Ручное перемещение: головки " + mask_string() + " остаются на своих Z (без выравнивания)");
            live_dz_on = true;
        }

        static StepperFrame[] new_frames(int n)
        {
            var a = new StepperFrame[n];
            for (int i = 0; i < n; i++) a[i] = new StepperFrame(new Point3d_GL(0, 0, 0), 0, 0);
            return a;
        }

        //---------------- головки и моторы ----------------
        public static int head_board(int h) { return h < 3 ? 2 : 1; }   // головки 1–3 — плата 2, 4–6 — плата 1
        public static int head_servo(int h) { return Math.Max(h, 0) % 3; }      // сервопривод/концевик захвата на своей плате (0..2)
        public static bool in_mask(int h, int mask) { return ((mask >> h) & 1) == 1; }
        public bool head_selected(int h) { return in_mask(h, print_mask); }

        public int z_motor(int h)
        {
            var a = settins_string?.head_z_motor;
            return (a != null && h >= 0 && h < a.Length) ? a[h] : 2 + 2 * (Math.Max(h, 0) % 3);   // 2, 4, 6
        }
        public int e_motor(int h)
        {
            var a = settins_string?.head_e_motor;
            return (a != null && h >= 0 && h < a.Length) ? a[h] : 3 + 2 * (Math.Max(h, 0) % 3);   // 3, 5, 7
        }
        public int z_motor() { return z_motor(tool_active); }
        public int e_motor() { return e_motor(tool_active); }

        public static int lead_of(int mask)
        {
            for (int h = 0; h < HEADS; h++) if (in_mask(h, mask)) return h;
            return -1;
        }
        // ведущая головка платы board в маске; -1 — на этой плате ничего не выбрано
        public static int board_lead(int board, int mask)
        {
            for (int h = 0; h < HEADS; h++) if (in_mask(h, mask) && head_board(h) == board) return h;
            return -1;
        }
        public int z_mask_of(int board, int mask)
        {
            int m = 0;
            for (int h = 0; h < HEADS; h++) if (in_mask(h, mask) && head_board(h) == board) m |= 1 << z_motor(h);
            return m;
        }
        public int e_mask_of(int board, int mask)
        {
            int m = 0;
            for (int h = 0; h < HEADS; h++) if (in_mask(h, mask) && head_board(h) == board) m |= 1 << e_motor(h);
            return m;
        }

        public double steps_mm_b(int board, int motor)
        {
            int[]? arr = board == 1 ? settins_string?.steps_per_mm1 : settins_string?.steps_per_mm2;
            if (arr != null && motor >= 0 && motor < arr.Length && arr[motor] > 0) return arr[motor];
            return 100;
        }
        public double steps_mm(int motor) { return steps_mm_b(1, motor); }

        public long[] pos_of_board(int board) { return board == 1 ? all_pos : all_pos2; }
        public double motor_mm(int motor) { return all_pos[motor] / steps_mm(motor); }
        public double motor_mm2(int motor) { return all_pos2[motor] / steps_mm_b(2, motor); }
        public double head_z_mm(int h) { var b = head_board(h); return pos_of_board(b)[z_motor(h)] / steps_mm_b(b, z_motor(h)); }
        public double head_e_mm(int h) { var b = head_board(h); return pos_of_board(b)[e_motor(h)] / steps_mm_b(b, e_motor(h)); }

        // cur_pos: X, Y (плата 1), Z и E ведущей головки (с её платы)
        public void update_cur_pos()
        {
            var h = tool_active;
            var p = pos_of_board(head_board(h));
            cur_pos = new long[] { all_pos[0], all_pos[1], p[z_motor(h)], p[e_motor(h)] };
        }
        public void set_all_pos(long[] pos8)
        {
            all_pos = (long[])pos8.Clone();
            update_cur_pos();
        }
        public void set_all_pos2(long[] pos8)
        {
            all_pos2 = (long[])pos8.Clone();
            if (head_board(tool_active) == 2) update_cur_pos();
        }

        //---------------- высоты сопел ----------------
        bool hit_ok(int h)
        {
            var s = settins_string;
            return s != null && s.nozzle_hit_ok != null && h >= 0 && h < s.nozzle_hit_ok.Length && s.nozzle_hit_ok[h];
        }
        // опорная головка — младшая из откалиброванных (обычно головка 1); -1 — нет ни одной
        public int hit_ref()
        {
            for (int h = 0; h < HEADS; h++) if (hit_ok(h)) return h;
            return -1;
        }
        // машинная Z касания луча; у неоткалиброванной — как у опорной (поправка 0)
        public double nozzle_hit(int h)
        {
            if (hit_ok(h)) return settins_string!.nozzle_z_hit[h];
            var r = hit_ref();
            return r >= 0 ? settins_string!.nozzle_z_hit[r] : 0;
        }
        // расстояние «луч → стол» головки h: своё, если измерено (M656); иначе — как у первой
        // головки, у которой оно измерено; если не измерено ни у одной — 0 (Z = 0 на луче, как раньше)
        public bool table_ok(int h)
        {
            var s = settins_string;
            return s != null && s.table_dz_ok != null && h >= 0 && h < s.table_dz_ok.Length && s.table_dz_ok[h];
        }
        public int table_ref()
        {
            for (int h = 0; h < HEADS; h++) if (table_ok(h)) return h;
            return -1;
        }
        public double table_dz_eff(int h)
        {
            if (table_ok(h)) return settins_string!.table_dz[h];
            var r = table_ref();
            return r >= 0 ? settins_string!.table_dz[r] : 0;
        }
        // машинная Z головки h, при которой сопло на столе, по калибровке лазером (без луча измерений — на луче)
        public double nozzle_table_laser(int h) { return nozzle_hit(h) + table_dz_eff(h); }

        // Высоты, выставленные вручную («Установить 0 здесь», M612 … 1): z_manual[h] — машинная Z головки h
        // в момент нажатия. Действуют при печати в ручной СК (M641 0), если они есть у всех головок маски;
        // иначе — калибровка лазером. Разница высот головок при печати = разница, выставленная вручную.
        bool manual_ok(int h)
        {
            var s = settins_string;
            return s != null && s.z_manual_ok != null && s.z_manual != null && h >= 0 && h < s.z_manual_ok.Length
                   && h < s.z_manual.Length && s.z_manual_ok[h];
        }
        public bool manual_heights_active()
        {
            if (dest_coordinate_system != coordinate_system.MANUAL) return false;
            int n = 0;
            for (int h = 0; h < HEADS; h++)
                if (in_mask(h, print_mask)) { if (!manual_ok(h)) return false; n++; }
            return n > 0;
        }
        // машинная Z головки h, на которой она печатает Z = 0 (по ней выравниваются головки и считаются кадры)
        public double nozzle_table(int h)
        {
            return manual_heights_active() && manual_ok(h) ? settins_string!.z_manual[h] : nozzle_table_laser(h);
        }

        // «Установить 0 здесь» с запоминанием высот: текущие машинные Z выбранных головок (на отбазированных
        // платах) — их высоты печати в ручной СК. Головки уже стоят как надо — выравнивать не нужно.
        // Возвращает, сколько головок запомнено.
        public int capture_manual_heights()
        {
            var s = settins_string;
            if (s == null) return 0;
            int n = 0, miss = 0;
            var log = new List<string>();
            for (int h = 0; h < HEADS; h++)
            {
                if (!in_mask(h, print_mask)) continue;
                var b = head_board(h);
                if ((b == 2 && !board2_active) || (b == 1 && !homed1) || (b == 2 && !homed2)) { miss++; continue; }
                s.z_manual[h] = Math.Round(head_z_mm(h), 4);
                s.z_manual_ok[h] = true;
                log.Add((h + 1) + ": Z " + s.z_manual[h].ToString(CultureInfo.InvariantCulture));
                n++;
            }
            // головки не из маски забываем: их высоты выставлялись под другой ноль
            for (int h = 0; h < HEADS; h++) if (!in_mask(h, print_mask)) s.z_manual_ok[h] = false;
            if (miss == 0 && n > 0) mask_aligned = true;
            Console.WriteLine(n > 0 ? "Ноль здесь: высоты головок запомнены (" + string.Join(", ", log) + ")" +
                                      (miss > 0 ? "; " + miss + " головок пропущено — их плата не отбазирована" : "")
                                    : "Ноль здесь: высоты не запомнены — платы выбранных головок не отбазированы (Home)");
            return n;
        }

        // поправка Z головки относительно опорной при печати, мм (её показывает пульт)
        public double nozzle_dz(int h)
        {
            var r = hit_ref();
            return r >= 0 ? nozzle_table_laser(h) - nozzle_table_laser(r) : 0;
        }
        public void set_nozzle_dz(int h, double dz)
        {
            var s = settins_string;
            if (s == null || h < 0 || h >= HEADS) return;
            var r = hit_ref();
            double base_z = r >= 0 ? nozzle_table_laser(r) : 0;
            if (r < 0) { s.nozzle_z_hit[0] = 0; s.nozzle_hit_ok[0] = true; base_z = table_dz_eff(0); }
            s.nozzle_z_hit[h] = base_z + dz - table_dz_eff(h);
            s.nozzle_hit_ok[h] = true;
            update_head_offsets();
        }

        // offset_nossle[h]: XY — где сопло h над лучом (точка луча для головки 1 минус шаг головки на
        // каретке), Z — касание стола (nozzle_table). AUTO = offset_nossle[ведущей] + подложка + offset_las_sys.
        public void update_head_offsets()
        {
            var s = settins_string;
            if (s == null) return;
            for (int h = 0; h < HEADS; h++)
            {
                offset_nossle[h].p_xyz = new Point3d_GL(
                    s.calibrate_nossle_x[0] - s.head_pitch_x[h],
                    s.calibrate_nossle_y[0] - s.head_pitch_y[h],
                    nozzle_table_laser(h));
            }
        }

        //---------------- кадры для плат ----------------
        // X, Y, Z, E кадра движения для платы board (шаги). Z кадра — машинная Z ведущей головки;
        // ведущая головка платы получает её со своей поправкой высоты сопла.
        public long[] board_frame(int board, StepperFrame fr, double e_abs_mm)
        {
            var res = new long[4];
            if (board == 1)
            {
                res[0] = (long)Math.Round(fr.p_xyz.x * steps_mm_b(1, 0));
                res[1] = (long)Math.Round(fr.p_xyz.y * steps_mm_b(1, 1));
            }
            else
            {
                res[0] = all_pos2[0];                     // стол во время участка стоит на месте
                res[1] = all_pos2[1];
            }
            var lb = board_lead(board, print_mask);
            if (lb >= 0)
            {
                var dz = live_dz_on ? live_dz[board] : nozzle_table(lb) - nozzle_table(tool_active);
                var z = fr.p_xyz.z + dz;
                res[2] = (long)Math.Round(z * steps_mm_b(board, z_motor(lb)));
                res[3] = (long)Math.Round(e_abs_mm * steps_mm_b(board, e_motor(lb)));
            }
            return res;
        }

        // время кадра платы 2 с подстройкой под плату 1 (синхронизация только по сети):
        // отстаёт — кадры чуть короче, убегает — чуть длиннее, не больше чем на 5 %
        public long sync_w(long w)
        {
            if (Math.Abs(sync_lag) < 2) return w;
            var k = Math.Clamp(0.01 * sync_lag, -0.05, 0.05);
            return (long)Math.Round(w * (1 - k));
        }

        // Начало участка в кольцевом буфере: сброс E ведущей головки и маски Z/E на каждой плате
        public List<StepperFrame> ring_setup_frames()
        {
            var res = new List<StepperFrame>();
            var b1 = board_lead(1, print_mask);
            var b2 = board_lead(2, print_mask);
            var reset_e = new StepperFrame(1, 587, b1 >= 0 ? "I" + e_motor(b1) + " C0" : "", true);
            reset_e.reset_extr = true;
            reset_e.mirror2 = true;
            reset_e.body2 = b2 >= 0 ? "I" + e_motor(b2) + " C0" : "";
            res.Add(reset_e);
            var masks = new StepperFrame(1, 588, "K" + z_mask_of(1, print_mask) + " L" + e_mask_of(1, print_mask), true);
            masks.mirror2 = true;
            masks.body2 = "K" + z_mask_of(2, print_mask) + " L" + e_mask_of(2, print_mask);
            res.Add(masks);
            return res;
        }

        // Смена набора головок: невыбранные Z — в парковку, выбранные — на парковку ведущей с
        // поправками высоты; ждать обе платы; затем маски буфера. move1/move2 — двигать ли Z на
        // плате 1/2 (до базирования положение Z неизвестно — тогда только маски).
        // Возвращает программу для start_alternate_prog; маску и ведущую головку меняет сразу.
        // park_z — Z ведущей вместо z_park_mm (NaN — z_park_mm); only — двигать только эти головки (бит h)
        public StepperFrame[] mask_change_prog(int mask, bool move1 = true, bool move2 = true,
                                               double park_z = double.NaN, int only = 0x3F)
        {
            var prog = new List<StepperFrame>();
            var lead = lead_of(mask);
            if (lead < 0) return prog.ToArray();
            var s = settins_string!;
            var park_lead = double.IsNaN(park_z) ? s.z_park_mm[lead] : park_z;
            for (int h = 0; h < HEADS; h++)
            {
                var b = head_board(h);
                if (b == 2 && !board2_active) continue;
                if ((b == 1 && !move1) || (b == 2 && !move2)) continue;
                if ((only >> h & 1) == 0) continue;
                var z = in_mask(h, mask) ? park_lead + nozzle_table(h) - nozzle_table(lead) : s.z_park_mm[h];
                prog.Add(new StepperFrame(b, 587, "I" + z_motor(h) + " P" + z.ToString(CultureInfo.InvariantCulture), false, 0));
            }
            if (prog.Count > 0) prog.Add(new StepperFrame(0, 1, board2_active ? 1 : 0, 0, 0, 0));   // ждать обе платы
            print_mask = mask;
            tool_active = lead;
            // обычная команда, без ожидания (не кинематический кадр: у него нет координат, и путь
            // start_alternate_prog принял бы его за точку траектории X0 Y0 Z0 — каретка ехала в ноль)
            var m = new StepperFrame(1, 588, "K" + z_mask_of(1, mask) + " L" + e_mask_of(1, mask), false, 0);
            m.mirror2 = true;
            m.body2 = "K" + z_mask_of(2, mask) + " L" + e_mask_of(2, mask);
            prog.Add(m);
            update_cur_pos();
            return prog.ToArray();
        }

        // Строка «off» для пульта: поправки Z шести головок, маска откалиброванных в сеансе,
        // затем расстояния «луч → стол» шести головок (мм) и маска головок, у которых оно измерено
        public string offsets_line()
        {
            var parts = new List<string> { "off" };
            for (int h = 0; h < HEADS; h++) parts.Add(Math.Round(nozzle_dz(h), 4).ToString(CultureInfo.InvariantCulture));
            parts.Add(calibrated_mask.ToString());
            int tm = 0;
            for (int h = 0; h < HEADS; h++)
            {
                parts.Add(Math.Round(table_dz_eff(h), 4).ToString(CultureInfo.InvariantCulture));
                if (table_ok(h)) tm |= 1 << h;
            }
            parts.Add(tm.ToString());
            return string.Join(" ", parts);
        }

        // «110100» — головки 1..6 печатают (1) или нет (0)
        public string mask_string()
        {
            var c = new char[HEADS];
            for (int h = 0; h < HEADS; h++) c[h] = head_selected(h) ? '1' : '0';
            return new string(c);
        }
    }

    public partial class StepperFrame
    {
        public bool mirror2 = false;     // команда платы 1, которую надо повторить плате 2
        public string? body2 = null;     // тело команды для платы 2 (null — как для платы 1)

        // Команды для отправки: кадр движения — обеим платам, mirror2 — обеим, остальное — как есть
        public string[] get_commands(StepperPrinter printer)
        {
            if (kinematic && movement)
            {
                printer.abs_pos_extr += printer.koef_extrus * e;
                long w = (long)(time_abs * printer.t_coef);
                if (printer.koef_vel > 0.01) w = (long)(w / printer.koef_vel);
                var p1 = printer.board_frame(1, this, printer.abs_pos_extr);
                var list = new List<string>
                {
                    "num1 M588 X" + p1[0] + " Y" + p1[1] + " Z" + p1[2] + " E" + p1[3] + " W" + w + " I" + prog_number + " J" + line_number
                };
                if (printer.board2_active)
                {
                    var p2 = printer.board_frame(2, this, printer.abs_pos_extr);
                    list.Add("num2 M588 X" + p2[0] + " Y" + p2[1] + " Z" + p2[2] + " E" + p2[3] + " W" + printer.sync_w(w) + " I" + prog_number + " J" + line_number);
                }
                return list.ToArray();
            }
            var c = get_command(printer);
            if (mirror2 && plate_num == 1 && printer.board2_active)
                return new[] { c, "num2 M" + com_num + " " + (body2 ?? body) };
            return new[] { c };
        }
    }
}
