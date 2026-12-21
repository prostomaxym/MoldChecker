import { memo } from "react"

// A fixed seed keeps the ridges, tree line and lights stable across progress events.
export const Landscape = memo(function Landscape() {
  let seed = 73
  function random() {
    seed = seed * 16807 % 2147483647
    return seed / 2147483647
  }
  const times = (n: number) => Array.from({ length: n }, (_, i) => i)
  function ridge(points: number[], color: string, rough: number) {
    let path = "M0 270"
    for (let i = 0; i < points.length - 1; i++) {
      const width = 850 / (points.length - 1)
      for (let j = 0; j < 20; j++) {
        const x = (i + j / 20) * width
        const y = points[i] + (points[i + 1] - points[i]) * j / 20 + (random() - .5) * rough
        path += `L${Math.round(x)} ${Math.round(y)}`
      }
    }
    return <path d={path + "L850 270Z"} fill={color} />
  }

  return <svg className="landscape" viewBox="0 0 850 270" aria-hidden="true">
    <defs>
      <radialGradient id="sky" cx="56%" cy="62%" r="58%">
        <stop stopColor="#efa564"/><stop offset=".32" stopColor="#935442"/>
        <stop offset=".63" stopColor="#413344"/><stop offset="1" stopColor="#10131c"/>
      </radialGradient>
      <linearGradient id="haze" x2="0" y2="1">
        <stop stopColor="#171927"/><stop offset="1" stopColor="#805048"/>
      </linearGradient>
      <linearGradient id="sun" x2="0" y2="1">
        <stop stopColor="#ffe0a0"/><stop offset="1" stopColor="#fc9552"/>
      </linearGradient>
      <filter id="grain"><feTurbulence baseFrequency=".55" numOctaves="3" stitchTiles="stitch"/></filter>
      <path id="pine" d="M0 0l-3 12 2-1-4 8 3-1-5 8 3-1-5 10 4-2-6 10 8-2v6h6v-6l8 2-6-10 4 2-5-10 3 1-5-8 3 1-4-8 2 1z"/>
    </defs>
    <path fill="url(#sky)" d="M0 0H850V270H0z"/>
    {times(125).map(i => <circle key={i} cx={random()*850} cy={random()*170} r={random()*.95}
      opacity={random()} fill="#ffd999"/>)}
    <circle cx="466" cy="125" r="66" fill="url(#sun)"/>
    {[72,85,111].map(r => <circle key={r} cx="466" cy="125" r={r} fill="none" stroke="#fbc581" opacity=".27" strokeWidth=".7"/>)}
    {times(17).map(i => <ellipse key={i} cx={180+random()*590} cy={84+random()*90} rx={random()*114} ry={random()*2.4} fill="#f8ac77" opacity=".23"/>)}
    {ridge([100,120,105,135,97,143,122,158,145,139,151,121,145,95,118,71,100],"#985a50",10)}
    {ridge([130,120,146,78,124,99,146,170,155,176,161,146,119,130,90,123,78,110],"#5c4048",13)}
    {ridge([70,142,120,181,128,170,193,176,204,171,150,161,139,82,130],"url(#haze)",8)}
    <path d="M363 101q8 -1 11 5 4-9 14-9-9 2-14 13-4-7-11-9m30-11q4-1 8 3 3-6 9-5-6 1-9 8-3-5-8-6m-44 33q6-2 8 2 4-6 8-5-4 1-8 8-2-4-8-5" fill="#382d36"/>
    <g fill="#1d1c2b">
      <path d="M487 180v-24h13v-20h18v-15h19v-13h78v22h18v28h16v26z"/>
      {[[499,116,10],[521,91,13],[538,67,15],[553,91,10],[570,34,21],[585,67,11],[602,57,15],[616,90,9],[629,116,13],[546,112,18],[581,103,19]].map(([x,y,w]) =>
        <g key={x} transform={`translate(${x},${y})`}>
          <path d={`M0 -10L1 0 ${w*.45} ${w*1.85}l4 4h-4V${175-y}h-${w}V${w*1.85+4}h-4l4-4Z`}/>
          <path fill="#332633" d={`M0 0v${w*1.85}h-${w*.45}z`}/>
          <path fill="#50363a" d={`M${-w/2} ${w*1.85+4}h3V${174-y}h-3z`}/>
          {times(4).map(i => <rect key={i} width="1.7" height={i===0?7:3} x={i%2?-3:1} y={w*2+9+i*12} fill="#ffb360" opacity={.3+random()*.7}/>)}
        </g>)}
      <path d="M570 25q12-7 26-2-8-1-10 2l8 2q-15-3-24 4z"/>
      <path d="M403 211v-42l109-25v40h-7q-3-49-22-14v21h-5q-3-47-24-14v23h-6q-3-48-19-16v17z"/>
    </g>
    {ridge([154,134,125,168,179,187,215,202,169,154,166,146,175,125,93],"#161824",8)}
    {times(165).map(i => {
      const x = random()*850
      const s = random() * (Math.abs(x-467)/310) + .12
      return <use key={i} href="#pine" transform={`translate(${x} ${247 - Math.abs(x-439)*.2-s*38}) scale(${s})`} fill="#10131d"/>
    })}
    {ridge([155,178,191,214,214,239,206,217,193,167],"#10131d",8)}
    {times(22).map(i => <use key={i} href="#pine" transform={`translate(${680+random()*160} ${85+random()*112}) scale(${random()*2+1})`} fill="#0c1019"/>)}
    <path d="M0 0H850V270H0z" filter="url(#grain)" opacity=".085"/>
  </svg>
})
