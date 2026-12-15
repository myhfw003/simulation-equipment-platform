/**
 * 界面上的中文标签。
 *
 * 取值都来自后端契约（语义角色、读写方向、参数类型），这里只做翻译，
 * 不在前端另造一套枚举——设备一多，两套名字必然走偏。
 */

export const SEMANTIC_LABEL: Record<string, string> = {
  Measurement: '测量', Setpoint: '给定', Status: '状态', Quality: '质量',
};

export const ACCESS_LABEL: Record<string, string> = {
  Read: '只读', Write: '只写', ReadWrite: '读写',
};

export const DIRECTION_LABEL: Record<string, string> = {
  In: '输入', Out: '输出',
};

export const PARAMETER_KIND_LABEL: Record<string, string> = {
  number: '数值', enum: '枚举', text: '文本',
};

export function label(table: Record<string, string>, value: string) {
  return table[value] ?? value;
}
