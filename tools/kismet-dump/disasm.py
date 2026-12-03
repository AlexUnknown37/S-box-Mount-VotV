import json, pathlib, sys
root=pathlib.Path(__file__).parent/'out'
def load(p):return json.loads(p.read_text(encoding='utf-8-sig'))
def disasm(p):
 a=load(p)
 offsets=load(p.with_name(p.name.replace('.uasset.json','.offsets.json')))
 def ref(i):
  if i==0:return 'null'
  return (a['Exports'][i-1] if i>0 else a['Imports'][-i-1])['ObjectName']
 def prop(x):
  if not x:return '_'
  if 'New' in x:return '.'.join(reversed(x['New']['Path'])) or '_'
  return ref(x['Old'])
 def fmt(x):
  k=x['$type'].split(',')[0].split('.')[-1][3:]
  f=fmt
  if k in ('InstanceVariable','LocalVariable','LocalOutVariable'):return ('@' if k=='InstanceVariable' else '')+prop(x['Variable'])
  if k in ('CallMath','FinalFunction','LocalFinalFunction','LocalVirtualFunction','VirtualFunction'):
   name=ref(x['StackNode']) if 'StackNode' in x else x['VirtualFunctionName']
   return name+'('+', '.join(map(f,x['Parameters']))+')'
  if k=='Context':return f(x['ObjectExpression'])+'.'+f(x['ContextExpression'])
  if k in ('Let','LetBool','LetObj','LetValueOnPersistentFrame'):
   return (prop(x['DestinationProperty']) if 'DestinationProperty' in x else f(x.get('VariableExpression',x.get('Variable'))))+' = '+f(x.get('AssignmentExpression',x.get('Expression')))
  if k=='StructMemberContext':return f(x['StructExpression'])+'.'+prop(x['StructMemberExpression'])
  if k=='ArrayGetByRef':return f(x['ArrayVariable'])+'['+f(x['ArrayIndex'])+']'
  if k in ('SetArray','ArrayConst'):
   return (f(x['AssigningProperty'])+' = ' if 'AssigningProperty' in x else '')+'['+', '.join(map(f,x['Elements']))+']'
  if k=='StructConst':return ref(x['Struct'])+'{'+', '.join(map(f,x['Value']))+'}'
  if k=='SwitchValue':
   return 'switch '+f(x['IndexTerm'])+' '+str([{i:f(j) if isinstance(j,dict) and '$type' in j and 'Expressions.' in j['$type'] else j for i,j in v.items() if i!='$type'} for v in x['Cases']])+' default '+f(x['DefaultTerm'])
  if k=='DynamicCast':return 'cast '+ref(x['ClassPtr'])+'('+f(x['Target'])+')'
  if k=='PrimitiveCast':return str(x['ConversionType'])+'('+f(x['Target'])+')'
  if k=='Jump':return 'goto '+str(x['CodeOffset'])
  if k=='JumpIfNot':return 'if !'+f(x['BooleanExpression'])+' goto '+str(x['CodeOffset'])
  if k=='ComputedJump':return 'goto *'+f(x['CodeOffsetExpression'])
  if k=='PushExecutionFlow':return 'push '+str(x['PushingAddress'])
  if k=='PopExecutionFlow':return 'pop'
  if k=='PopExecutionFlowIfNot':return 'if !'+f(x['BooleanExpression'])+' pop'
  if k=='Return':return 'return '+f(x['ReturnExpression'])
  if k=='ObjectConst':return ref(x['Value'])
  if k in ('ByteConst','FloatConst','IntConst','SkipOffsetConst'):return str(x['Value'])
  if k in ('NameConst','StringConst'):return repr(x['Value'])
  if k=='VectorConst':return str(tuple(v for n,v in x['Value'].items() if n!='$type'))
  if k in ('Self','True','False','Nothing','NoObject','EndOfScript'):return k.lower()
  return k+str({i:v for i,v in x.items() if i!='$type'})
 lines=[]
 for e in a['Exports']:
  code=e.get('ScriptBytecode')
  if not code:continue
  name=e['ObjectName']
  entries=offsets[name]
  assert len(entries)==len(code)
  lines.extend(['',name])
  lines.extend(f'{offset:5} {fmt(op)}' for offset,op in zip(entries,code))
 return '\n'.join(lines)
for p in root.glob('*.uasset.json'):
 if not any(s.lower() in p.name.lower() for s in sys.argv[1:]) and len(sys.argv)>1:continue
 if p.with_name(p.name.replace('.uasset.json','.offsets.json')).exists():
  p.with_name(p.name.replace('.uasset.json','.kismet.txt')).write_text(disasm(p),encoding='utf-8')
